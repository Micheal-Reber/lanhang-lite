using System;
using System.Diagnostics;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Lanhang.Desktop.Services;

/// <summary>
/// Windows 通知。用 WindowsAppSDK 的 AppNotificationManager —— 未打包应用也能用，
/// 比传统 Win32 Toast 省掉「注册 AUMID + 建开始菜单快捷方式 + 写注册表」那一整套
/// （少任何一步都会静默失败，见 docs/windows-ui-spec.md §6）。
/// </summary>
public sealed class NotificationService
{
    private bool _registered;

    public bool TryRegister()
    {
        if (_registered) return true;
        try
        {
            AppNotificationManager.Default.Register();
            _registered = true;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[notify] 注册失败：{ex.Message}");
            return false;
        }
    }

    public void Show(string title, string body)
    {
        if (!_registered && !TryRegister()) return;

        try
        {
            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(body)
                .BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[notify] 发送失败：{ex.Message}");
        }
    }
}
