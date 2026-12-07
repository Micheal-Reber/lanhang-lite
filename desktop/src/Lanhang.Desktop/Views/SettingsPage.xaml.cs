using System;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 设置页。code-behind 只做三件纯 View 的事：
/// 首次加载时让 ViewModel 读一遍设置、关闭警告条、退出登录前弹确认框。
/// 每一项的持久化与生效逻辑都在 <see cref="SettingsViewModel"/>。
/// </summary>
public sealed partial class SettingsPage : Page
{
    private bool _loaded;

    public SettingsPage(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        ViewModel.SignedOut += (_, _) => App.MainWindowRef?.AfterLogout();
        Loaded += OnLoaded;
    }

    public SettingsViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        ViewModel.Load();
    }

    private void OnWarningClosed(InfoBar sender, object args) => ViewModel.DismissWarningCommand.Execute(null);

    private async void OnLogoutClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "退出登录",
            Content = "将清除本机的登录态与 Cookie。课表缓存保留，重新登录后照常显示。",
            PrimaryButtonText = "退出",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.SignOutCommand.Execute(null);
        }
    }
}
