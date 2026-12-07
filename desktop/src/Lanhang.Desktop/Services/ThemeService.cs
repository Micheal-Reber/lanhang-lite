using Lanhang.Core.Services;
using Microsoft.UI.Xaml;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 主题应用。放在服务层而不是窗口里：设置页、启动流程都要用它，
/// 而 ViewModel 不应该知道具体窗口控件。
/// </summary>
public sealed class ThemeService
{
    private readonly Session _session;
    private Window? _window;

    public ThemeService(Session session)
    {
        _session = session;
    }

    public void Attach(Window window) => _window = window;

    /// <summary>light | dark | system</summary>
    public string Mode
    {
        get => _session.ThemeMode;
        set => _session.ThemeMode = value;
    }

    public ElementTheme Current => _session.ThemeMode switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public void Apply()
    {
        if (_window?.Content is FrameworkElement root)
        {
            root.RequestedTheme = Current;
        }
    }
}
