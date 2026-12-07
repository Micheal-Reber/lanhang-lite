using System;
using System.IO;
using System.Linq;
using Lanhang.Core.Models;
using Lanhang.Core.Services;
using Lanhang.Desktop.Services;
using Lanhang.Desktop.Views;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Lanhang.Desktop;

/// <summary>
/// 应用外壳：标题栏、导航、托盘、窗口生命周期。
///
/// 这里刻意只放「窗口/导航」这类纯 Shell 职责 —— 业务逻辑在 ViewModel 与 Services 里，
/// 这个文件不应随着功能增加而变长。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly Session _session;
    private readonly ThemeService _theme;
    private readonly NavigationService _navigation;
    private readonly ReminderService _reminders;
    private readonly NotificationService _notifications;

    private readonly AppWindow _appWindow;
    private TrayIcon? _tray;
    private bool _exiting;

    public MainWindow(
        Session session,
        ThemeService theme,
        NavigationService navigation,
        ReminderService reminders,
        NotificationService notifications)
    {
        InitializeComponent();

        _session = session;
        _theme = theme;
        _navigation = navigation;
        _reminders = reminders;
        _notifications = notifications;

        Title = "蓝航 Lite";

        // 标题栏与内容一体：系统按钮仍由 Windows 绘制，这是 Win11 现代应用的通行做法。
        // `--classic-titlebar` 是排查开关：怀疑「点不进去」与扩展标题栏有关时用它对照。
        var classicTitleBar = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--classic-titlebar", StringComparison.OrdinalIgnoreCase));

        if (classicTitleBar)
        {
            ExtendsContentIntoTitleBar = false;
            RootGrid.RowDefinitions[0].Height = new GridLength(0);
            AppTitleBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            // 🔴 构造时布局还没跑，AppTitleBar 的实际尺寸是 0；
            // SetTitleBar 在尺寸为 0 时会把整窗当作拖动区（控件收不到点击）。
            // 布局完成后再设一次，让它拿到真实的 48px 高。
            if (Content is FrameworkElement root)
            {
                root.Loaded += (_, _) =>
                {
                    SetTitleBar(AppTitleBar);
                    // 激活一次：某些情况下窗口显示但不拿焦点，第一次点击只用来激活，
                    // 用户会以为「点不进去」。
                    Activate();
                };
            }
        }

        ApplyBackdrop();
        _theme.Attach(this);
        _theme.Apply();

        _appWindow = ConfigureWindow();
        _appWindow.Closing += OnAppWindowClosing;

        _navigation.Attach(ContentFrame);
        _notifications.TryRegister();
        _tray = new TrayIcon("蓝航 Lite", ActivateFromTray, ExitApp);

        if (_session.IsLoggedIn)
        {
            Nav.IsPaneVisible = true;
            Nav.IsEnabled = true;
            Nav.SelectedItem = Nav.MenuItems[0];
            _reminders.ApplyEnabledState();
        }
        else
        {
            // 未登录时**隐藏**导航而不是禁用：
            // 禁用的 NavigationView 会把内部 Frame 的内容一块拦掉 hit-test，
            // 表现为「登录页的输入框 / 按钮点不动」（2026-12-07 用户反馈）。
            // 登录页需要全宽，所以导航条直接收起，容器保持可用、内容可点。
            Nav.IsPaneVisible = false;
            _navigation.NavigateTo<LoginPage>();
        }
    }

    /// <summary>Mica 优先，Win10 回退 Acrylic，再不行纯色</summary>
    private void ApplyBackdrop()
    {
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
    }

    private AppWindow ConfigureWindow()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        // 1180×760：七列课表每列约 146px，刚好放得下「课程名 + 教室」两行
        appWindow.Resize(new SizeInt32(1180, 760));

        // exe 已内嵌图标；这里再显式设一次，保证未打包模式下任务栏/Alt+Tab 也正确
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }

        return appWindow;
    }

    /// <summary>登录成功后由 LoginPage 调用</summary>
    public void AfterLogin()
    {
        Nav.IsPaneVisible = true;
        Nav.IsEnabled = true;
        Nav.SelectedItem = Nav.MenuItems[0];
        _navigation.NavigateTo<SchedulePage>();
        _reminders.ApplyEnabledState();
    }

    /// <summary>退出登录后回到登录页</summary>
    public void AfterLogout()
    {
        _reminders.Stop();
        // 同上：切回登录页时导航条要收起，但不能置 Enabled=false（否则登录页控件全部失活）
        Nav.IsPaneVisible = false;
        Nav.SelectedItem = null;
        _navigation.NavigateTo<LoginPage>();
    }

    /// <summary>课表刷新后推给提醒服务，省掉轮询读盘</summary>
    public void NotifyScheduleChanged(ScheduleData data) => _reminders.UpdateSchedule(data);

    /// <summary>开机自启（--tray）时直接进托盘，不弹窗前打扰</summary>
    public void HideToTray() => _appWindow.Hide();

    private void ActivateFromTray()
    {
        _appWindow.Show();
        Activate();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting) return;

        // 收进托盘的前提是托盘真的建起来了；否则会变成「关不掉」
        if (_tray?.IsAvailable == true && _session.CloseToTray)
        {
            args.Cancel = true;
            sender.Hide();

            // 窗口一消失，用户会以为程序退了 —— 第一次给一条通知说明它还在后台。
            if (!_session.TrayHintShown)
            {
                _notifications.Show("蓝航 Lite 仍在后台运行",
                    "课前提醒继续生效。要彻底退出，请右键托盘图标选择「退出」。");
                _session.TrayHintShown = true;
            }
        }
    }

    /// <summary>再次双击程序时把已有窗口提到前台（单实例）</summary>
    public void BringToFront()
    {
        _appWindow.Show();
        Activate();
    }

    public void ExitApp()
    {
        _exiting = true;
        _reminders.Stop();
        _tray?.Dispose();
        Application.Current.Exit();
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!_session.IsLoggedIn)
        {
            _navigation.NavigateTo<LoginPage>();
            return;
        }

        if (args.IsSettingsSelected)
        {
            _navigation.NavigateTo<SettingsPage>();
            return;
        }

        var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        switch (tag)
        {
            case "grades":
                _navigation.NavigateTo<GradesPage>();
                break;
            case "campusnet":
                _navigation.NavigateTo<CampusNetPage>();
                break;
            case "moments":
                _navigation.NavigateTo<MomentsPage>();
                break;
            default:
                _navigation.NavigateTo<SchedulePage>();
                break;
        }
    }
}
