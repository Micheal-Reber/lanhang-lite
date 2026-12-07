using System;
using System.Collections.Generic;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 发布动态对话框。code-behind 只负责「选文件、移除选中的图片」这类纯 View 动作，
/// 压缩 / 上传 / 发布都在 <see cref="PublishMomentViewModel"/>。
/// </summary>
public sealed partial class PublishMomentDialog : ContentDialog
{
    public PublishMomentDialog(PublishMomentViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        ViewModel.Published += OnPublished;
        ViewModel.Reset();

        // 按钮可用性跟着状态走（ContentDialog 的 IsPrimaryButtonEnabled 不是 DP 绑定友好的，
        // 用属性变化事件手动同步最直接）
        ViewModel.PropertyChanged += (_, _) => SyncPrimaryButton();
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    public PublishMomentViewModel ViewModel { get; }

    /// <summary>发布成功（带 feed_id）</summary>
    public event EventHandler<string>? Published;

    private void SyncPrimaryButton()
    {
        IsPrimaryButtonEnabled = ViewModel.CanPublish;
    }

    private void OnPublished(object? sender, string feedId)
    {
        Published?.Invoke(this, feedId);
        Hide();
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // 发布是异步的：先取消自动关闭，成功后再自己关
        args.Cancel = true;
        _ = ViewModel.PublishCommand.ExecuteAsync(null);
    }

    private async void OnPickImagesClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.Thumbnail,
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
        };

        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif" })
        {
            picker.FileTypeFilter.Add(ext);
        }

        // WinUI 3 的 Picker 必须绑定到具体窗口，否则直接抛异常
        if (App.MainWindowRef is { } window)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        }

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        await ViewModel.AddFilesAsync(new List<StorageFile>(files));
    }

    private void OnRemoveImageClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PublishImage image })
        {
            ViewModel.RemoveImageCommand.Execute(image);
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Reset();
        SyncPrimaryButton();
    }
}
