using System;
using Lanhang.Desktop.Helpers;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 课表页。code-behind 只做两件事：
/// 1. 首次进页面时触发加载；
/// 2. 把 ViewModel 产出的数据画成网格（创建控件属于 View 职责）。
/// 周次推算、缓存、错误文案全在 <see cref="ScheduleViewModel"/>。
/// </summary>
public sealed partial class SchedulePage : Page
{
    private bool _loaded;

    public SchedulePage(ScheduleViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        ViewModel.GridInvalidated += (_, _) =>
            ScheduleGridRenderer.Render(GridHost, ViewModel.Days);

        Loaded += OnLoaded;
    }

    public ScheduleViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        await ViewModel.InitializeAsync();

        // 提醒服务复用这份数据，避免它每次轮询都读盘
        if (ViewModel.Data is { } data)
        {
            App.MainWindowRef?.NotifyScheduleChanged(data);
        }
    }
}
