using System;
using System.IO;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 崩溃与未处理异常的落盘记录。
///
/// 为什么必须有：未打包 WinUI 应用在 `OnLaunched` 里抛异常时，表现往往是
/// **进程还在、窗口没有**（或干脆静默退出），用户只会说「打不开」，
/// 没有任何线索。把堆栈写到 %LOCALAPPDATA% 是唯一能自证的方式。
/// </summary>
public static class CrashLog
{
    public static string FilePath => Path.Combine(StoragePaths.DefaultRoot(), "crash.log");

    public static void Write(string context, Exception? exception)
    {
        try
        {
            var directory = StoragePaths.DefaultRoot();
            Directory.CreateDirectory(directory);

            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}\n{exception}\n\n";
            File.AppendAllText(FilePath, text);
        }
        catch
        {
            // 记日志失败不能再抛，否则就成死循环了
        }
    }
}
