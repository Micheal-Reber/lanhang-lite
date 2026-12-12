namespace Lanhang.Core.Services;

/// <summary>
/// 本地存储位置。抽出来是为了让测试能指到临时目录（不污染真实用户数据），
/// 而不是在每个服务里各自拼 %LOCALAPPDATA%。
/// </summary>
public sealed class StoragePaths
{
    public StoragePaths(string? root = null)
    {
        Root = root ?? DefaultRoot();
        Directory.CreateDirectory(Root);
    }

    public static string DefaultRoot() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LanhangLite");

    public string Root { get; }

    public string CacheDir => Path.Combine(Root, "cache");

    public string StoreFile => Path.Combine(Root, "store.json");

    public string CookieFile => Path.Combine(Root, "cookies.json");

    /// <summary>写临时文件再覆盖目标，避免中途崩溃或断电把 JSON 写截断。</summary>
    internal static void WriteTextAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}
