using System;
using System.Linq;
using System.Threading.Tasks;
using Lanhang.Core;
using Lanhang.Core.Services;
using Lanhang.Desktop.Services;
using Lanhang.Desktop.ViewModels;
using Lanhang.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Windows.AppLifecycle;
using Microsoft.UI.Xaml;

namespace Lanhang.Desktop;

/// <summary>
/// 组合根：所有服务与 ViewModel 在这里注册，页面/窗口通过构造函数注入依赖。
///
/// 不用 Generic Host：WinUI 应用没有托管的生命周期循环，<see cref="Application.OnLaunched"/> 就是入口，
/// 自己持有 ServiceProvider 比塞一个 Host 更直白。
/// </summary>
public partial class App : Application
{
    private static IServiceProvider? _services;

    public static IServiceProvider Services =>
        _services ?? throw new InvalidOperationException("DI 容器尚未初始化（只应在 OnLaunched 之后访问）");

    /// <summary>主窗口引用：登录页成功、设置页换主题时需要它</summary>
    public static MainWindow? MainWindowRef { get; private set; }

    public App()
    {
        InitializeComponent();

        // 未打包 WinUI 应用抛异常时常常只表现成「进程在、窗口没有」，
        // 所以三条逃逸路径全部落盘，否则用户只能报「打不开」。
        UnhandledException += (_, e) =>
        {
            CrashLog.Write("UnhandledException", e.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            CrashLog.Write("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("UnobservedTaskException", e.Exception);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 单实例：已经有一个在跑时，第二次双击不该再开一个窗口（托盘会出现两个图标）
        if (!TryBecomePrimaryInstance())
        {
            Environment.Exit(0);
            return;
        }

        try
        {
            var collection = new ServiceCollection();
            ConfigureServices(collection);
            _services = collection.BuildServiceProvider();

            var startHidden = Environment.GetCommandLineArgs()
                .Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

            var window = _services.GetRequiredService<MainWindow>();
            MainWindowRef = window;
            window.Activate();

            // 开机自启时不弹窗：托盘常驻即可，用户点图标再出来
            if (startHidden)
            {
                window.HideToTray();
            }
        }
        catch (Exception ex)
        {
            // 启动阶段失败一定要让用户看见，否则就是「双击没反应」
            CrashLog.Write("OnLaunched", ex);
            ShowFatal(ex);
        }
    }

    /// <summary>
    /// 单实例保护。
    ///
    /// 没有它的时候：点 ✕ 收进托盘 → 再双击 exe → 又开一个进程 →
    /// 托盘出现两个图标、提醒响两次，用户以为「上一次已经退出了」。
    ///
    /// 已有实例时把激活重定向过去（那边的窗口会被提到前台），本进程直接退出。
    /// </summary>
    private static bool TryBecomePrimaryInstance()
    {
        try
        {
            var main = AppInstance.FindOrRegisterForKey("LanhangLite.Main");

            if (main.IsCurrent)
            {
                main.Activated += (_, _) =>
                {
                    // 激活回调不在 UI 线程，必须转过去；窗口还没建好时忽略即可
                    MainWindowRef?.DispatcherQueue.TryEnqueue(() => MainWindowRef?.BringToFront());
                };
                return true;
            }

            main.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs())
                .AsTask()
                .Wait(TimeSpan.FromSeconds(3));

            return false;
        }
        catch (Exception ex)
        {
            // 注册失败（极少见）时退回「正常开窗」，别让用户双击后什么都不发生
            CrashLog.Write("SingleInstance", ex);
            return true;
        }
    }

    /// <summary>启动失败时的兜底提示：WinUI 窗口还没起来，只能用原生 MessageBox</summary>
    private static void ShowFatal(Exception ex)
    {
        var message =
            "蓝航 Lite 启动失败。\n\n" +
            $"{ex.GetType().Name}: {ex.Message}\n\n" +
            $"详细堆栈已写入：\n{CrashLog.FilePath}";

        try
        {
            // 🔴 标题**不能**叫「蓝航 Lite」：那会让「MainWindowTitle 是否等于蓝航 Lite」
            // 这条启动自检把弹窗误判成主窗口（2026-12-07 被坑过一次）。
            NativeMethods.MessageBoxW(IntPtr.Zero, message, "蓝航 Lite · 启动失败",
                0x00000010 /* MB_ICONERROR */);
        }
        catch
        {
            // 弹窗都失败就只剩日志了
        }
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // ---- core：网络、会话、仓储、规则（注册逻辑在 Lanhang.Core 里，自测与单测共用）----
        services.AddLanhangCore();

        // ---- 桌面服务 ----
        services.AddSingleton<NotificationService>();
        services.AddSingleton<ReminderService>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<CredentialStore>();
        services.AddSingleton<NavigationService>();

        // ---- ViewModels ----
        services.AddTransient<LoginViewModel>();
        services.AddTransient<ScheduleViewModel>();
        services.AddTransient<GradesViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<CampusNetViewModel>();
        services.AddTransient<MomentsViewModel>();
        services.AddTransient<MomentProfileViewModel>();
        services.AddTransient<MomentMessagesViewModel>();
        services.AddTransient<MomentsFilterViewModel>();
        services.AddTransient<MomentSearchViewModel>();
        services.AddTransient<PublishMomentViewModel>();

        // ---- Views ----
        services.AddSingleton<MainWindow>();
        services.AddTransient<LoginPage>();
        services.AddTransient<SchedulePage>();
        services.AddTransient<GradesPage>();
        services.AddTransient<SettingsPage>();
        services.AddTransient<CampusNetPage>();
        services.AddTransient<MomentsPage>();
    }
}
