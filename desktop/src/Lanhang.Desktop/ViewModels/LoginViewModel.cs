using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>
/// 登录页状态。
///
/// 密码只活在这个对象里：登录成功后立刻清空，不落盘、不回显。
/// PasswordBox 不支持双向绑定（微软刻意的安全设计），由 View 在点登录前把
/// 明文塞进 <see cref="Password"/> —— 这是 View 的职责，不是业务逻辑。
/// </summary>
public sealed partial class LoginViewModel : ObservableObject
{
    private readonly AuthenticationService _auth;

    [ObservableProperty]
    private string account;

    [ObservableProperty]
    private string password = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? errorMessage;

    public LoginViewModel(AuthenticationService auth, Session session)
    {
        _auth = auth;
        // 记住上次学号；密码永远不记
        account = session.Username;
    }

    public event EventHandler? SignedIn;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsInteractive => !IsBusy;

    [RelayCommand]
    private async Task SignInAsync()
    {
        if (IsBusy) return;

        if (string.IsNullOrWhiteSpace(Account) || string.IsNullOrEmpty(Password))
        {
            ErrorMessage = "请填写学号和密码";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;

        var error = await _auth.SignInAsync(Account.Trim(), Password);

        if (error is null)
        {
            // 登录成功后再探一次：免得界面进去了、数据全是 401
            var alive = await _auth.ProbeAsync();
            if (!alive)
            {
                error = "登录成功但会话不可用，请重试（反复失败先在学校门户登录一次）";
            }
        }

        Password = "";
        IsBusy = false;

        if (error is not null)
        {
            ErrorMessage = error;
            return;
        }

        SignedIn?.Invoke(this, EventArgs.Empty);
    }
}
