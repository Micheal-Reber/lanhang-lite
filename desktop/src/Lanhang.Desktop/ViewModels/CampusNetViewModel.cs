using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Services;
using Lanhang.Desktop.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>
/// 校园网页状态与操作。
///
/// 认证流程本身在 <see cref="CampusNetApi"/>（四步协议 + 签名），这里只负责：
/// 判断前置条件（有没有校园网 IP / 门户通不通）、把错误翻成人话、驱动界面状态。
/// </summary>
public sealed partial class CampusNetViewModel : ObservableObject
{
    /// <summary>门户读不出身份域时的兜底，与 Android 端一致</summary>
    private static readonly string[] FallbackDomains = ["@stu.nchu.edu.cn", "@nchu.edu.cn", "@tmp"];

    private readonly CampusNetApi _api;
    private readonly Session _session;
    private readonly CredentialStore _credentials;

    private string _acId = "";
    private string? _ip;
    private string? _sessionUser;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOffline))]
    private bool isOnline;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    private bool isBusy;

    [ObservableProperty]
    private string statusTitle = "尚未检测";

    [ObservableProperty]
    private string statusDetail = "点右上角刷新，检测当前网络状态";

    [ObservableProperty]
    private string account;

    [ObservableProperty]
    private string password;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? errorMessage;

    /// <summary>门户可达 = 在校园网内。不可达时连接按钮禁用，避免「点了没反应」</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConnect))]
    private bool isReachable;

    [ObservableProperty]
    private int domainIndex;

    [ObservableProperty]
    private bool rememberPassword = true;

    public CampusNetViewModel(CampusNetApi api, Session session, CredentialStore credentials)
    {
        _api = api;
        _session = session;
        _credentials = credentials;

        account = session.Username;
        password = credentials.LoadPassword() ?? "";

        foreach (var domain in FallbackDomains) Domains.Add(domain);
    }

    public ObservableCollection<string> Domains { get; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsInteractive => !IsBusy;

    public bool IsOffline => !IsOnline;

    public bool CanConnect => IsReachable && IsInteractive && !IsOnline;

    /// <summary>选中的身份域；用户自己在账号里写了 @ 就以账号为准</summary>
    private string SelectedDomain =>
        DomainIndex >= 0 && DomainIndex < Domains.Count ? Domains[DomainIndex] : FallbackDomains[0];

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorMessage = null;

        try
        {
            _ip = _api.LocalIpv4();

            try
            {
                ApplyStatus(await _api.StatusAsync());
                IsReachable = true;
            }
            catch (ApiException)
            {
                // 门户打不通：多半不在校园网内
                IsReachable = false;
                IsOnline = false;
                StatusTitle = "未连接校园网";
                StatusDetail = _ip is null
                    ? "没取到私网 IP：请连校园 WiFi 或插宿舍网线"
                    : $"本机 {_ip}，但门户 10.1.88.4 不可达";
                return;
            }

            // 状态拿得到，顺手探测 ac_id 与身份域，供后续登录使用
            _acId = await _api.DetectAcIdAsync() ?? "1";

            var domains = await _api.DetectDomainsAsync(_acId);
            if (domains is { Count: > 0 })
            {
                var previous = SelectedDomain;
                Domains.Clear();
                foreach (var domain in domains) Domains.Add(domain);

                // 保持用户原先选中的域（如果还在列表里）
                DomainIndex = Math.Max(0, Domains.IndexOf(previous));
            }
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"检测失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyStatus(Lanhang.Core.Models.NetStatus status)
    {
        IsOnline = status.Online;
        _sessionUser = status.SessionUser;

        if (!status.Online)
        {
            StatusTitle = "已连接校园网，但未认证";
            StatusDetail = _ip is null ? "点「连接校园网」开始认证" : $"本机 {_ip} · 点「连接校园网」开始认证";
            return;
        }

        var parts = new List<string> { status.Ip ?? _ip ?? "" };
        if (!string.IsNullOrEmpty(status.OnlineText)) parts.Add($"已在线 {status.OnlineText}");
        if (!string.IsNullOrEmpty(status.Balance)) parts.Add($"余额 {status.Balance} 元");

        StatusTitle = $"已认证：{status.Username}";
        StatusDetail = string.Join(" · ", parts.FindAll(p => !string.IsNullOrWhiteSpace(p)));
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (IsBusy || IsOnline) return;

        var accountText = Account.Trim();
        if (string.IsNullOrEmpty(accountText) || string.IsNullOrEmpty(Password))
        {
            ErrorMessage = "请填写学号和密码";
            return;
        }

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            _ip ??= _api.LocalIpv4();
            if (string.IsNullOrEmpty(_ip))
            {
                ErrorMessage = "没取到校园网 IP：请先连校园 WiFi 或插宿舍网线";
                return;
            }

            if (string.IsNullOrEmpty(_acId))
            {
                _acId = await _api.DetectAcIdAsync() ?? "1";
            }

            // 用户自己写了 @域 就以账号为准（CampusNetApi 内部会判断）
            IReadOnlyList<string> domains = accountText.Contains('@')
                ? new[] { accountText }
                : new[] { SelectedDomain };

            var result = await _api.LoginAsync(accountText, Password, _acId, _ip, domains);

            if (result.Message == CampusNetApi.AlreadyOnline)
            {
                StatusTitle = "该 IP 已在线";
                StatusDetail = "没有新建会话，无需重复认证";
            }

            if (RememberPassword)
            {
                if (!_credentials.SavePassword(Password))
                {
                    ErrorMessage = "密码已用于本次认证，但加密保存失败（DPAPI 不可用）";
                }
            }
            else
            {
                _credentials.ClearPassword();
            }

            // 认证成功是权威结果；再查一次状态是为了显示时长与余额
            ApplyStatus(await _api.StatusAsync());
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"认证失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        if (IsBusy) return;

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var sessionUser = _sessionUser ?? (Account.Contains('@') ? Account : Account + SelectedDomain);
            _ip ??= _api.LocalIpv4() ?? "";
            if (string.IsNullOrEmpty(_acId)) _acId = "1";

            await _api.LogoutAsync(sessionUser, _ip, _acId);
            ApplyStatus(await _api.StatusAsync());
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"下线失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnRememberPasswordChanged(bool value)
    {
        if (!value) _credentials.ClearPassword();
    }
}
