using System;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 登录页。code-behind 只剩两件事：
/// 1. 把 PasswordBox 的明文交给 ViewModel（控件不支持绑定密码，这是微软刻意的设计）；
/// 2. 登录成功后请 Shell 切到课表。
/// 校验、请求、错误文案全在 <see cref="LoginViewModel"/> 里。
/// </summary>
public sealed partial class LoginPage : Page
{
    public LoginPage(LoginViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        ViewModel.SignedIn += OnSignedIn;

        // 进页面就把焦点放进输入框：一来少一次点击，二来「键盘输入是否有效」可以直接看出来
        Loaded += (_, _) => AccountBox.Focus(FocusState.Programmatic);
    }

    public LoginViewModel ViewModel { get; }

    private void OnSignedIn(object? sender, EventArgs e) => App.MainWindowRef?.AfterLogin();

    private void OnLoginClick(object sender, RoutedEventArgs e)
    {
        // 先同步明文，再执行命令：Button 的 Command 与 Click 的先后顺序不可依赖
        ViewModel.Password = PasswordBox.Password;
        if (ViewModel.SignInCommand.CanExecute(null))
        {
            ViewModel.SignInCommand.Execute(null);
            PasswordBox.Password = "";
        }
    }

    /// <summary>
    /// 键盘操作：学号 / 密码框里按 Enter 等价点「登录」（规范 §7：全程键盘可完成登录）。
    /// KeyDown 冒泡到 Page 上由这里统一接，避免每个输入框都挂一遍。
    /// </summary>
    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            OnLoginClick(this, new RoutedEventArgs());
        }
    }
}
