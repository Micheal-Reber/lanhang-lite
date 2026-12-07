using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 托盘图标。手写 Shell_NotifyIcon，不引第三方托盘库：
/// H.NotifyIcon 之类要跟 WindowsAppSDK / WinRT.Runtime 版本对齐，
/// 之前 SettingsCard 就是被这种耦合坑了一次（CS1705）。这里只用 user32，零版本风险。
///
/// 菜单用 Win32 TrackPopupMenu，不是 XAML 菜单 —— 系统原生的右键菜单（含暗色主题、
/// 高 DPI、键盘操作）全部由系统负责，比自己画一个更像 Windows。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int WM_TRAYICON = WM_APP + 1;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;

    private const int NIF_MESSAGE = 0x1;
    private const int NIF_ICON = 0x2;
    private const int NIF_TIP = 0x4;
    private const int NIM_ADD = 0x0;
    private const int NIM_DELETE = 0x2;

    private const uint MF_STRING = 0x0;
    private const uint MF_SEPARATOR = 0x800;
    private const uint TPM_RETURNCMD = 0x100;
    private const uint TPM_RIGHTBUTTON = 0x2;

    private const int ID_OPEN = 1;
    private const int ID_EXIT = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public int cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName,
        uint dwStyle, int x, int y, int width, int height, IntPtr hWndParent, IntPtr hMenu,
        IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, int uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y,
        int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex,
        out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInstance, string lpszName, uint uType,
        int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x10;
    private const int SM_CXSMICON = 49;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly string _className;
    private readonly WndProcDelegate _wndProc; // 必须持有引用，否则被 GC 后回调落到野指针
    private readonly Action _onActivate;
    private readonly Action _onExit;

    private IntPtr _hwnd;
    private IntPtr _icon;
    private bool _added;

    public TrayIcon(string tooltip, Action onActivate, Action onExit)
    {
        _onActivate = onActivate;
        _onExit = onExit;
        _className = "LanhangTray_" + Guid.NewGuid().ToString("N")[..8];
        _wndProc = WindowProc;

        try
        {
            var hInstance = GetModuleHandleW(null);
            var wc = new WNDCLASSEXW
            {
                cbSize = Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                lpszClassName = _className,
            };

            var atom = RegisterClassExW(ref wc);
            if (atom == 0)
            {
                Debug.WriteLine($"[tray] RegisterClassEx 失败：{Marshal.GetLastWin32Error()}");
                return;
            }

            _hwnd = CreateWindowExW(0, _className, "LanhangTray", 0, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                Debug.WriteLine($"[tray] CreateWindowEx 失败：{Marshal.GetLastWin32Error()}");
                return;
            }

            _icon = LoadAppIcon();

            var data = new NOTIFYICONDATAW
            {
                cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAYICON,
                hIcon = _icon,
                szTip = tooltip,
            };

            _added = Shell_NotifyIconW(NIM_ADD, ref data);
            if (!_added)
            {
                Debug.WriteLine("[tray] Shell_NotifyIcon(NIM_ADD) 失败");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[tray] 初始化失败：{ex.Message}");
        }
    }

    /// <summary>托盘创建成功才允许「关闭时收进托盘」，否则用户会关不掉程序</summary>
    public bool IsAvailable => _added;

    private static IntPtr LoadAppIcon()
    {
        // 优先用随包带的 ico，并按系统小图标尺寸取（150% 缩放下托盘要 24px，
        // 直接拿 exe 里最大的图标让系统缩放会糊）
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(icoPath))
            {
                var size = Math.Clamp(GetSystemMetrics(SM_CXSMICON), 16, 64);
                var fromFile = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, size, size, LR_LOADFROMFILE);
                if (fromFile != IntPtr.Zero) return fromFile;
            }
        }
        catch
        {
            // 落到下面的 exe 提取
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var count = ExtractIconExW(exe, 0, out var large, out var small, 1);
                if (count > 0)
                {
                    if (small != IntPtr.Zero) return small;
                    if (large != IntPtr.Zero) return large;
                }
            }
        }
        catch
        {
            // 取不到就用系统默认图标
        }

        const int IDI_APPLICATION = 32512;
        return LoadIconW(IntPtr.Zero, (IntPtr)IDI_APPLICATION);
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TRAYICON)
        {
            var mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);
            switch (mouseMessage)
            {
                case WM_LBUTTONUP:
                case WM_LBUTTONDBLCLK:
                    _onActivate();
                    return IntPtr.Zero;
                case WM_RBUTTONUP:
                    ShowContextMenu();
                    return IntPtr.Zero;
            }
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        try
        {
            if (!GetCursorPos(out var point)) return;

            var menu = CreatePopupMenu();
            AppendMenuW(menu, MF_STRING, ID_OPEN, "打开蓝航 Lite");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, ID_EXIT, "退出");

            // TrackPopupMenu 要求窗口在前台，否则点菜单外面不会消失
            SetForegroundWindow(_hwnd);
            var command = TrackPopupMenu(menu,
                TPM_RETURNCMD | TPM_RIGHTBUTTON, point.X, point.Y, 0, _hwnd, IntPtr.Zero);
            DestroyMenu(menu);
            PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

            switch (command)
            {
                case ID_OPEN:
                    _onActivate();
                    break;
                case ID_EXIT:
                    _onExit();
                    break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[tray] 菜单失败：{ex.Message}");
        }
    }

    public void Dispose()
    {
        try
        {
            if (_added)
            {
                var data = new NOTIFYICONDATAW
                {
                    cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
                    hWnd = _hwnd,
                    uID = 1,
                };
                Shell_NotifyIconW(NIM_DELETE, ref data);
                _added = false;
            }

            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }

            if (_icon != IntPtr.Zero)
            {
                DestroyIcon(_icon);
                _icon = IntPtr.Zero;
            }

            UnregisterClassW(_className, GetModuleHandleW(null));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[tray] 释放失败：{ex.Message}");
        }
    }
}
