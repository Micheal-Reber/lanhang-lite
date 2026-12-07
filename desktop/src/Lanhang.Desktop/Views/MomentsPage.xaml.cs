using System;
using System.Threading.Tasks;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 工作圈页。code-behind 只做 View 该做的事：
/// 首次加载、滚动到底部触发翻页、按钮点击转命令、弹评论框 / 图片查看 / 个人主页。
/// 数据与状态全在 <see cref="MomentsViewModel"/>。
/// </summary>
public sealed partial class MomentsPage : Page
{
    private readonly MomentProfileViewModel _profile;
    private readonly PublishMomentViewModel _publish;
    private readonly MomentsFilterViewModel _filter;
    private readonly MomentSearchViewModel _search;
    private ScrollViewer? _listScroll;
    private bool _loaded;

    public MomentsPage(MomentsViewModel viewModel, MomentProfileViewModel profile,
        PublishMomentViewModel publish, MomentMessagesViewModel messages, MomentsFilterViewModel filter,
        MomentSearchViewModel search)
    {
        _search = search;
        ViewModel = viewModel;
        _profile = profile;
        _publish = publish;
        _filter = filter;
        Messages = messages;

        _filter.Changed += async (_, _) => await ViewModel.LoadFirstPageAsync();

        // 在个人资料里屏蔽/解除屏蔽后，时间线跟着重算
        _profile.FilterChanged += async (_, _) => await ViewModel.LoadFirstPageAsync();

        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public MomentsViewModel ViewModel { get; }

    /// <summary>互动消息（只为「未读数」与弹窗服务）</summary>
    public MomentMessagesViewModel Messages { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        HookScrollViewer();
        await ViewModel.LoadFirstPageAsync();

        // 进页面顺手查一次未读，给按钮上的数字用
        _ = Messages.RefreshUnreadAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_listScroll is not null)
        {
            _listScroll.ViewChanged -= OnListScrollViewChanged;
            _listScroll = null;
        }
    }

    /// <summary>
    /// 无限滚动：ListView 内部才有 ScrollViewer，得从可视树里找。
    /// 距底部 240px 开始预取 —— 取太晚会有「滑到底停住等一下」的观感。
    /// </summary>
    private void HookScrollViewer()
    {
        _listScroll = FindDescendant<ScrollViewer>(Posts);
        if (_listScroll is not null)
        {
            _listScroll.ViewChanged += OnListScrollViewChanged;
        }
    }

    private async void OnListScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_listScroll is null || e.IsIntermediate) return;
        if (_listScroll.ScrollableHeight <= 0) return;

        if (_listScroll.VerticalOffset >= _listScroll.ScrollableHeight - 240)
        {
            await ViewModel.LoadMoreIfNeededAsync();
        }
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;

            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }

        return null;
    }

    // ---------------- 发布 / 消息 ----------------

    private async void OnPublishClick(object sender, RoutedEventArgs e)
    {
        var dialog = new PublishMomentDialog(_publish) { XamlRoot = XamlRoot };

        dialog.Published += async (_, _) =>
        {
            // 发成功就回到顶部刷新一次，让新动态出现
            await ViewModel.LoadFirstPageAsync();
        };

        await dialog.ShowAsync();
    }

    private async void OnMessagesClick(object sender, RoutedEventArgs e)
    {
        var dialog = new MomentMessagesDialog(Messages) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }

    private async void OnDetailClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MomentFeedItem item }) return;

        var dialog = new MomentDetailDialog(item, ViewModel) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }

    /// <summary>我的动态：复用个人主页，只是把 userId 换成自己</summary>
    private async void OnMyMomentsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new MomentProfileDialog(_profile) { XamlRoot = XamlRoot };

        await _profile.LoadAsync(ViewModel.SelfUserId);
        await dialog.ShowAsync();
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        var dialog = new MomentSearchDialog(_search) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }

    private async void OnFilterClick(object sender, RoutedEventArgs e)
    {
        var dialog = new MomentsFilterDialog(_filter) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
    }

    // ---------------- 交互 ----------------

    private async void OnLikeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MomentFeedItem item })
        {
            await ViewModel.ToggleLikeCommand.ExecuteAsync(item);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MomentFeedItem item }) return;

        var confirm = new ContentDialog
        {
            Title = "删除这条动态？",
            Content = "删除后无法恢复。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.DeletePostCommand.ExecuteAsync(item);
        }
    }

    private async void OnCommentClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MomentFeedItem item }) return;

        var input = new TextBox
        {
            Header = "评论",
            PlaceholderText = "说点什么…",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 72,
        };

        var dialog = new ContentDialog
        {
            Title = $"评论 {item.Author.Name} 的动态",
            Content = input,
            PrimaryButtonText = "发送",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        await ViewModel.AddCommentCommand.ExecuteAsync(
            new MomentsViewModel.AddCommentRequest(item.FeedId, input.Text));
    }

    /// <summary>点头像 / 名字 → 个人主页（Dialog，不打断时间线）</summary>
    private async void OnAuthorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string userId } || string.IsNullOrEmpty(userId)) return;

        var dialog = new MomentProfileDialog(_profile) { XamlRoot = XamlRoot };

        await _profile.LoadAsync(userId);
        await dialog.ShowAsync();
    }

    /// <summary>点图 → 查看大图（ScrollViewer 自带缩放：Ctrl+滚轮 / 触控板捏合）</summary>
    private async void OnImageTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url } || string.IsNullOrWhiteSpace(url)) return;

        var image = new Image
        {
            Stretch = Stretch.Uniform,
            MaxHeight = 620,
            Source = new BitmapImage(new Uri(url)),
        };

        var scroll = new ScrollViewer
        {
            Content = image,
            ZoomMode = ZoomMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Enabled,
            MinZoomFactor = 0.5f,
            MaxZoomFactor = 4f,
        };

        var dialog = new ContentDialog
        {
            Title = "查看图片",
            Content = scroll,
            CloseButtonText = "关闭",
            XamlRoot = XamlRoot,
        };

        await dialog.ShowAsync();
    }
}
