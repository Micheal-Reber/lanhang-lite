using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Services;
using Lanhang.Desktop.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>
/// 设置页状态。
///
/// 每个开关都是「属性 → 立即持久化 → 通知服务生效」三步，没有"保存"按钮：
/// Windows 设置页就是这种即时生效的交互。
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    /// <summary>初始化时控件会被赋值，别让这些赋值反过来写设置</summary>
    private bool _loading = true;

    private readonly Session _session;
    private readonly ThemeService _theme;
    private readonly ReminderService _reminder;
    private readonly AuthenticationService _auth;

    [ObservableProperty]
    private int themeIndex;

    [ObservableProperty]
    private bool reminderEnabled;

    [ObservableProperty]
    private int leadMinutesIndex;

    [ObservableProperty]
    private bool closeToTray;

    [ObservableProperty]
    private bool startupEnabled;

    [ObservableProperty]
    private string accountText = "未登录";

    [ObservableProperty]
    private string accountHint = "登录态只保存在本机";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? warningMessage;

    [ObservableProperty]
    private bool isAboutOpen;

    public SettingsViewModel(Session session, ThemeService theme, ReminderService reminder, AuthenticationService auth)
    {
        _session = session;
        _theme = theme;
        _reminder = reminder;
        _auth = auth;
    }

    public event EventHandler? SignedOut;

    public static int[] LeadMinutes { get; } = [0, 10, 15, 20, 30];

    public bool HasWarning => !string.IsNullOrEmpty(WarningMessage);

    public void Load()
    {
        _loading = true;

        ThemeIndex = _session.ThemeMode switch
        {
            "light" => 1,
            "dark" => 2,
            _ => 0,
        };

        ReminderEnabled = _session.ReminderEnabled;

        var index = Array.IndexOf(LeadMinutes, _session.ReminderLeadMinutes);
        LeadMinutesIndex = index >= 0 ? index : 1;

        CloseToTray = _session.CloseToTray;

        // 以注册表实际状态为准（用户可能在别处删过）
        var startup = StartupService.IsEnabled();
        _session.StartupEnabled = startup;
        StartupEnabled = startup;

        AccountText = string.IsNullOrEmpty(_session.Name)
            ? (string.IsNullOrEmpty(_session.Username) ? "未登录" : _session.Username)
            : $"{_session.Name}（{_session.Username}）";

        AccountHint = string.IsNullOrEmpty(_session.UserId)
            ? "登录态只保存在本机"
            : $"用户 ID {_session.UserId} · 登录态只保存在本机";

        _loading = false;
    }

    partial void OnThemeIndexChanged(int value)
    {
        if (_loading) return;
        _theme.Mode = value switch { 1 => "light", 2 => "dark", _ => "system" };
        _theme.Apply();
    }

    partial void OnReminderEnabledChanged(bool value)
    {
        if (_loading) return;
        _session.ReminderEnabled = value;
        _reminder.ApplyEnabledState();
    }

    partial void OnLeadMinutesIndexChanged(int value)
    {
        if (_loading) return;
        if (value >= 0 && value < LeadMinutes.Length)
        {
            _session.ReminderLeadMinutes = LeadMinutes[value];
        }
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        if (_loading) return;
        _session.CloseToTray = value;
    }

    partial void OnStartupEnabledChanged(bool value)
    {
        if (_loading) return;

        if (!StartupService.Apply(value))
        {
            WarningMessage = "写注册表失败，可能被组策略限制。开机自启没有生效。";
            _loading = true;
            StartupEnabled = StartupService.IsEnabled();
            _loading = false;
            return;
        }

        _session.StartupEnabled = value;
        WarningMessage = null;
    }

    [RelayCommand]
    private void DismissWarning() => WarningMessage = null;

    [RelayCommand]
    private void SignOut()
    {
        _auth.SignOut();
        SignedOut?.Invoke(this, EventArgs.Empty);
    }
}
