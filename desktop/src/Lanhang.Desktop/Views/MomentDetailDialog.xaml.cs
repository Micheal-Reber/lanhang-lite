using System;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 单条动态详情。
///
/// 时间线卡片已经把正文/图/赞/评论全展开了，详情页的价值是**不被打断**：
/// 在看某一条时不必滚回列表，评论发完就地刷新这一条。
/// </summary>
public sealed partial class MomentDetailDialog : ContentDialog
{
    private readonly MomentsViewModel _moments;

    public MomentDetailDialog(MomentFeedItem item, MomentsViewModel moments)
    {
        Item = item;
        _moments = moments;

        InitializeComponent();
    }

    public MomentFeedItem Item { get; }

    private async void OnSendCommentClick(object sender, RoutedEventArgs e)
    {
        var text = CommentBox.Text?.Trim() ?? "";
        if (text.Length == 0) return;

        await _moments.AddCommentCommand.ExecuteAsync(
            new MomentsViewModel.AddCommentRequest(Item.FeedId, text));

        CommentBox.Text = "";
        Hide();
    }

    private async void OnLikeClick(object sender, RoutedEventArgs e)
    {
        await _moments.ToggleLikeCommand.ExecuteAsync(Item);
    }

    private async void OnImageTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url } || string.IsNullOrWhiteSpace(url)) return;

        var image = new Image
        {
            Stretch = Stretch.Uniform,
            MaxHeight = 560,
            Source = new BitmapImage(new Uri(url)),
        };

        var dialog = new ContentDialog
        {
            Title = "查看图片",
            Content = new ScrollViewer
            {
                Content = image,
                ZoomMode = ZoomMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
            CloseButtonText = "关闭",
            XamlRoot = XamlRoot,
        };

        await dialog.ShowAsync();
    }
}
