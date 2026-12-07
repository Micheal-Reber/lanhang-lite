using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Models;
using Lanhang.Core.Services;
using Lanhang.Desktop.Helpers;
using Windows.Storage;

namespace Lanhang.Desktop.ViewModels;

/// <summary>待发布的一张图：本地预览 + 上传后的 URL</summary>
public sealed partial class PublishImage : ObservableObject
{
    public string FileName { get; init; } = "";
    public string LocalPath { get; init; } = "";
    public long Bytes { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool uploaded;

    [ObservableProperty]
    private string url = "";

    public string SizeText => Bytes > 0 ? $"{Bytes / 1024} KB" : "";

    public string StatusText => Uploaded ? "已上传" : "待上传";
}

/// <summary>
/// 发布动态：文本 + 图片（选图 → 压缩 → 上传 → 发布）。
///
/// 边界：压缩在 <see cref="ImageCompressor"/>（WinRT），上传在 Core 的
/// <see cref="MediaUploadService"/>，业务编排在这里，控件全在 View。
/// </summary>
public sealed partial class PublishMomentViewModel : ObservableObject
{
    private const int MaxImages = 9;

    private readonly MomentsApi _moments;
    private readonly MediaUploadService _media;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPublish))]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPublish))]
    private string text = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? errorMessage;

    [ObservableProperty]
    private string progressText = "";

    public PublishMomentViewModel(MomentsApi moments, MediaUploadService media)
    {
        _moments = moments;
        _media = media;
    }

    /// <summary>发布成功（参数为新动态 feed_id，可能为空）</summary>
    public event EventHandler<string>? Published;

    public ObservableCollection<PublishImage> Images { get; } = new();

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsInteractive => !IsBusy;

    public bool HasImages => Images.Count > 0;

    public bool CanPublish => !IsBusy && (!string.IsNullOrWhiteSpace(Text) || Images.Count > 0);

    public int RemainingImageSlots => Math.Max(0, MaxImages - Images.Count);

    public string CounterText => $"{Text.Length} 字 · {Images.Count}/{MaxImages} 张图";

    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(CounterText));

    public void Reset()
    {
        Text = "";
        ErrorMessage = null;
        ProgressText = "";
        Images.Clear();
        OnPropertyChanged(nameof(HasImages));
        OnPropertyChanged(nameof(RemainingImageSlots));
        OnPropertyChanged(nameof(CounterText));
        OnPropertyChanged(nameof(CanPublish));
    }

    /// <summary>加入已选文件（先压缩到本地临时目录，预览用的就是压缩后的图）</summary>
    public async Task AddFilesAsync(IReadOnlyList<StorageFile> files)
    {
        if (files.Count == 0) return;

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "lanhang-moments");
            Directory.CreateDirectory(tempDir);

            var maxBytes = await _media.MaxBytesAsync();

            foreach (var file in files)
            {
                if (Images.Count >= MaxImages)
                {
                    ErrorMessage = $"最多只能选 {MaxImages} 张图";
                    break;
                }

                if (!file.Path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) &&
                    !file.Path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) &&
                    !file.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                    !file.Path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) &&
                    !file.Path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) &&
                    !file.Path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                {
                    ErrorMessage = $"「{file.Name}」不是支持的图片格式";
                    continue;
                }

                var target = Path.Combine(tempDir, $"moment_{Guid.NewGuid():N}.jpg");
                var bytes = await ImageCompressor.CompressToJpegAsync(file, target, quality: 0.85f);

                // 服务端上限（通常是 10MB，够用）；超了降一档质量再压一次
                if (bytes > maxBytes)
                {
                    bytes = await ImageCompressor.CompressToJpegAsync(file, target, quality: 0.6f);
                }

                if (bytes > maxBytes)
                {
                    ErrorMessage = $"「{file.Name}」压缩后仍有 {bytes / 1024 / 1024}MB，超过服务端上限";
                    continue;
                }

                Images.Add(new PublishImage
                {
                    FileName = Path.GetFileName(target),
                    LocalPath = target,
                    Bytes = bytes,
                });
            }

            OnPropertyChanged(nameof(HasImages));
            OnPropertyChanged(nameof(RemainingImageSlots));
            OnPropertyChanged(nameof(CounterText));
            OnPropertyChanged(nameof(CanPublish));
        }
        catch (Exception ex)
        {
            ErrorMessage = $"读取图片失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void RemoveImage(PublishImage image)
    {
        Images.Remove(image);
        OnPropertyChanged(nameof(HasImages));
        OnPropertyChanged(nameof(RemainingImageSlots));
        OnPropertyChanged(nameof(CounterText));
        OnPropertyChanged(nameof(CanPublish));
    }

    [RelayCommand]
    private async Task PublishAsync()
    {
        if (!CanPublish) return;

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var published = new List<PublishedMedia>();

            for (var i = 0; i < Images.Count; i++)
            {
                var image = Images[i];
                ProgressText = $"正在上传第 {i + 1}/{Images.Count} 张图…";

                await using var stream = File.OpenRead(image.LocalPath);
                var url = await _media.UploadAsync(stream, image.FileName);

                image.Url = url;
                image.Uploaded = true;

                published.Add(new PublishedMedia
                {
                    Type = 0,
                    Url = url,
                    Thumbnail = url,
                    Digest = "",
                });
            }

            ProgressText = "正在发布…";
            var feedId = await _moments.PublishFeedAsync(Text, published);

            ProgressText = "";
            Published?.Invoke(this, feedId ?? "");
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"发布失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
            ProgressText = "";
        }
    }
}
