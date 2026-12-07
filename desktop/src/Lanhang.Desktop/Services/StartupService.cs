using System;
using System.IO;
using Microsoft.Win32;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 开机自启：写 HKCU 的 Run 键（不需要管理员，卸载时清掉即可）。
/// 用注册表而不是启动文件夹：路径里有空格也不用担心快捷方式被拖走。
/// </summary>
public static class StartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LanhangLite";

    public static string? CurrentExecutablePath =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Lanhang.Desktop.exe");

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(ValueName) is string value && value.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>@return 是否成功（注册表被策略锁死时会失败，不要静默当成功）</summary>
    public static bool Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return false;

            if (enabled)
            {
                key.SetValue(ValueName, $"\"{CurrentExecutablePath}\" --tray");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[startup] 写注册表失败：{ex.Message}");
            return false;
        }
    }
}
