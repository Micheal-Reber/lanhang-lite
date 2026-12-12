using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lanhang.Core.Services;

/// <summary>
/// Cookie 容器。对应 engine 里 ApiClient 内嵌的那个 OkHttp CookieJar。
///
/// 为什么不用 HttpClientHandler 的 CookieContainer：
/// 1. 需要「只清 miniapp 域、保留 RCESESSIONID」这种按域操作（会话失效重登要用）；
/// 2. 需要把 Cookie 明文落盘（重启不丢），并且能整份导出排查；
/// 3. 服务端的 session cookie 没有 Expires，CookieContainer 对会话 Cookie 的
///    跨进程持久化行为不透明。
///
/// 匹配规则照抄 RFC6265 / OkHttp：domain-match + path-match + Secure 只走 https。
/// </summary>
public sealed class CookieJar
{
    private readonly object _lock = new();
    private readonly List<CookieRecord> _cookies = new();
    private readonly string _path;

    public CookieJar(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "cookies.json");
        Load();
    }

    public sealed class CookieRecord
    {
        public string Domain { get; set; } = "";
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
        public string Path { get; set; } = "/";
        /// <summary>UTC；null = 会话 Cookie（关闭程序即失效）</summary>
        public DateTime? Expires { get; set; }
        public bool Secure { get; set; }
        public bool HttpOnly { get; set; }

        public string Key => $"{Domain}|{Name}";
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<CookieRecord>>(File.ReadAllText(_path));
            if (list is null) return;
            var now = DateTime.UtcNow;
            lock (_lock)
            {
                _cookies.AddRange(list.Where(c =>
                    c.Expires is null || c.Expires > now));
            }
        }
        catch
        {
            // 损坏就重建，不让启动失败
        }
    }

    public void Save()
    {
        try
        {
            lock (_lock)
            {
                StoragePaths.WriteTextAtomic(
                    _path,
                    JsonSerializer.Serialize(_cookies, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch
        {
        }
    }

    /// <summary>把响应里的 Set-Cookie 收进来（可能有多条）</summary>
    public void StoreFromResponse(Uri requestUri, IEnumerable<string> setCookieHeaders)
    {
        var changed = false;
        lock (_lock)
        {
            foreach (var raw in setCookieHeaders)
            {
                var record = Parse(raw, requestUri);
                if (record is null) continue;

                // 删除语义：Max-Age<=0 或 Expires 已过 → 移除同名同域
                if (record.Expires is { } exp && exp <= DateTime.UtcNow)
                {
                    _cookies.RemoveAll(c =>
                        c.Name == record.Name && string.Equals(c.Domain, record.Domain, StringComparison.OrdinalIgnoreCase));
                    changed = true;
                    continue;
                }

                _cookies.RemoveAll(c =>
                    c.Name == record.Name &&
                    string.Equals(c.Domain, record.Domain, StringComparison.OrdinalIgnoreCase) &&
                    c.Path == record.Path);
                _cookies.Add(record);
                changed = true;
            }
        }

        if (changed) Save();
    }

    private static CookieRecord? Parse(string header, Uri requestUri)
    {
        var parts = header.Split(';');
        if (parts.Length == 0) return null;

        var pair = parts[0];
        var eq = pair.IndexOf('=');
        if (eq <= 0) return null;

        var record = new CookieRecord
        {
            Name = pair[..eq].Trim(),
            Value = pair[(eq + 1)..].Trim(),
            Domain = requestUri.Host,
            Path = DefaultPath(requestUri),
        };

        foreach (var attr in parts.Skip(1))
        {
            var kv = attr.Split('=', 2);
            var key = kv[0].Trim().ToLowerInvariant();
            var val = kv.Length > 1 ? kv[1].Trim() : "";

            switch (key)
            {
                case "domain":
                    if (!string.IsNullOrWhiteSpace(val)) record.Domain = val.TrimStart('.');
                    break;
                case "path":
                    if (!string.IsNullOrWhiteSpace(val)) record.Path = val;
                    break;
                case "expires":
                    if (DateTime.TryParse(val, CultureInfo.InvariantCulture,
                            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
                    {
                        record.Expires = dt;
                    }
                    break;
                case "max-age":
                    if (long.TryParse(val, out var seconds))
                    {
                        record.Expires = seconds <= 0
                            ? DateTime.UnixEpoch
                            : DateTime.UtcNow.AddSeconds(seconds);
                    }
                    break;
                case "secure":
                    record.Secure = true;
                    break;
                case "httponly":
                    record.HttpOnly = true;
                    break;
            }
        }

        return record;
    }

    private static string DefaultPath(Uri uri)
    {
        var path = uri.AbsolutePath;
        if (string.IsNullOrEmpty(path) || path[0] != '/') return "/";
        var lastSlash = path.LastIndexOf('/');
        return lastSlash <= 0 ? "/" : path[..lastSlash];
    }

    /// <summary>给某个 URL 拼 Cookie 头；没有匹配的返回 null</summary>
    public string? HeaderFor(Uri uri)
    {
        lock (_lock)
        {
            var matched = _cookies.Where(c => Matches(c, uri)).ToList();
            if (matched.Count == 0) return null;
            return string.Join("; ", matched.Select(c => $"{c.Name}={c.Value}"));
        }
    }

    private static bool Matches(CookieRecord c, Uri uri)
    {
        if (c.Secure && uri.Scheme != "https") return false;
        return DomainMatch(uri.Host, c.Domain) && PathMatch(uri.AbsolutePath, c.Path);
    }

    private static bool DomainMatch(string host, string domain)
    {
        if (string.Equals(host, domain, StringComparison.OrdinalIgnoreCase)) return true;
        return host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathMatch(string requestPath, string cookiePath)
    {
        if (requestPath == cookiePath) return true;
        if (!requestPath.StartsWith(cookiePath, StringComparison.Ordinal)) return false;
        return cookiePath.EndsWith('/') || requestPath.Length > cookiePath.Length && requestPath[cookiePath.Length] == '/';
    }

    /// <summary>
    /// 取登录会话 Cookie 的值。
    ///
    /// 🔴 必须用 `https://.../api/` 这个探测 URL：登录下发的 RCESESSIONID 带 `path=/api`，
    /// 用根路径去匹配会漏掉它（Android 侧踩过，见 AGENTS.md §1.4）。
    /// </summary>
    public string? FirstSessionCookieValue(string baseUrl)
    {
        var probe = new Uri(baseUrl.TrimEnd('/') + "/api/");
        lock (_lock)
        {
            var list = _cookies.Where(c => Matches(c, probe)).ToList();
            return list.FirstOrDefault(c => c.Name.Equals("RCESESSIONID", StringComparison.OrdinalIgnoreCase))?.Value
                ?? list.FirstOrDefault(c => c.Name.Equals("JSESSIONID", StringComparison.OrdinalIgnoreCase))?.Value
                ?? list.FirstOrDefault()?.Value;
        }
    }

    public bool HasMiniappSession()
    {
        lock (_lock)
        {
            return _cookies.Any(c => c.Domain.Contains("miniapp", StringComparison.OrdinalIgnoreCase));
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _cookies.Clear();
        }
        Save();
    }

    /// <summary>只清某一类域的 Cookie（如 miniapp 会话失效时），保留统一身份会话</summary>
    public void ClearMatching(string domainPart)
    {
        lock (_lock)
        {
            _cookies.RemoveAll(c => c.Domain.Contains(domainPart));
        }
        Save();
    }

    public IReadOnlyList<CookieRecord> Snapshot()
    {
        lock (_lock)
        {
            return _cookies.ToList();
        }
    }
}
