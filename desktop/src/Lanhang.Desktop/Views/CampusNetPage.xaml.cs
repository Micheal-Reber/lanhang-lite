using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 校园网认证页。code-behind 只做三件事：首次进页面时检测状态、
/// 把 PasswordBox 的明文交给 ViewModel、转发两个按钮的点击。
/// 四步协议与签名在 <see cref="Lanhang.Core.Services.CampusNetApi"/>，
/// 状态机与错误文案在 <see cref="CampusNetViewModel"/>。
/// </summary>
public sealed partial class CampusNetPage : Page
{
    private bool _loaded;

    public CampusNetPage(CampusNetViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public CampusNetViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        // 记住的密码只在内存里还原到控件，不显示在界面文案里
        PasswordBox.Password = ViewModel.Password;

        await ViewModel.RefreshCommand.ExecuteAsync(null);
    }

    private void OnConnectClick(object sender, RoutedEventArgs e)
    {
        // 先同步明文再执行命令：Button 的 Click 与 Command 的先后顺序不可依赖
        ViewModel.Password = PasswordBox.Password;

        if (ViewModel.ConnectCommand.CanExecute(null))
        {
            ViewModel.ConnectCommand.Execute(null);
        }
    }

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.DisconnectCommand.CanExecute(null))
        {
            ViewModel.DisconnectCommand.Execute(null);
        }
    }
}
