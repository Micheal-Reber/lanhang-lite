using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lanhang.Core.Models;

namespace Lanhang.Core.Services;

/// <summary>
/// 校园网（深澜 Srun 5.2）认证。对应 engine 的 campusnet/SrunApi.kt。
///
/// 桌面端与 Android 的差异只有一处：**不需要把 socket 绑到某张网卡**。
/// Android 上「未认证的校园网没有默认路由，系统把默认网络判成蜂窝」，
/// 所以必须用 Network.getSocketFactory() 绑到 WiFi/以太网那张网卡；
/// PC 上要么在校园网（有默认路由），要么不在，直接走默认路由即可。
/// 我们只取本机私有 IPv4 作为签名参数。
///
/// 🔴 账号必须是「学号 + 身份域」：深澜接 LDAP，裸学号查不到会回 E2531（界面显示「账号不存在」，
/// 极误导）。域从门户的 select#domain 读，读不到才用兜底表。
/// </summary>
public sealed class CampusNetApi
{
    /// <summary>认证门户：仅校园网内可达（连不上就是判据）</summary>
    public const string Portal = "http://10.1.88.4";

    /// <summary>网络认证自助服务（改密码 / 查在线设备）。公网可达，但 SSO 回跳要校内网</summary>
    public const string SelfServiceUrl = "http://srunwebserver.device.nchu.edu.cn:8800/site/nchu";

    /// <summary>这个 IP 已经在线上（没有新建会话，也不需要密码）</summary>
    public const string AlreadyOnline = "ip_already_online";

    private const string UserAgent =
        "Mozilla/5.0 (Linux; Android 13) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Chrome/120.0.0.0 Mobile Safari/537.36";

    private const string EncVer = "srun_bx1";
    private const string Ns = "200";
    private const string Type = "1";
    private const string EcodeUserNotFound = "E2531";

    /// <summary>门户读不出身份域时的兜底（学校当前配置：学生 / 教职工 / 其他）</summary>
    private static readonly string[] FallbackDomains = ["@stu.nchu.edu.cn", "@nchu.edu.cn", "@tmp"];

    private static readonly Regex AcIdPattern = new("ac_id=(\\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex ErrorCodePattern = new("E\\d{4}", RegexOptions.IgnoreCase);
    private static readonly Regex DomainSelectPattern = new(
        "<select[^>]*\\bid=[\"']domain[\"'][^>]*>(.*?)</select>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex DomainOptionPattern = new(
        "<option\\s+value=[\"']([^\"']*)[\"']([^>]*)>",
        RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> ErrorMessages = new()
    {
        ["E2531"] = "账号不存在：请确认身份域选对了（学生 @stu / 教职工 @nchu）",
        ["E2553"] = "密码错误",
        ["E2901"] = "密码错误（LDAP 校验失败）",
        ["E2532"] = "操作过于频繁，请稍后再试",
        ["E2533"] = "账号已被锁定，请 5 分钟后再试",
        ["E2616"] = "账号欠费，请先充值",
        ["E2620"] = "该 IP 已在线",
        ["E2806"] = "账号已被停用",
        ["E2842"] = "在线设备数超限",
    };

    private readonly HttpClient _http;

    public CampusNetApi()
    {
        // 不跟随重定向：detectAcId 要看第一跳的 Location
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
    }

    public Action<string>? Log { get; set; }

    // ==================== 本机地址 ====================

    /// <summary>
    /// 本机在校园网内的私有 IPv4；拿不到返回 null。
    ///
    /// PC 上只认「私有地址」：校园网是 10.x，宿舍网线/校园 WiFi 都落在私网段。
    /// 公网地址（如连着手机热点）拿去认证一定失败，所以宁可返回 null 让界面报
    /// 「没拿到校园网 IP」，也不要拿错地址去试。
    /// </summary>
    public string? LocalIpv4()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Where(a => !IPAddress.IsLoopback(a) && IsPrivate(a) && !a.ToString().StartsWith("169.254."))
                .Select(a => a.ToString())
                .FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log?.Invoke($"枚举网卡失败：{ex.Message}");
            return null;
        }
    }

    private static bool IsPrivate(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b[0] == 10
               || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
               || (b[0] == 192 && b[1] == 168);
    }

    // ==================== 查询 ====================

    /// <summary>
    /// 在线状态。连不上门户会抛（文案 = 未连接校园网），
    /// 连得上但没登录返回 `Online = false` —— 这两种情况对用户的含义完全不同。
    /// </summary>
    public async Task<NetStatus> StatusAsync(CancellationToken ct = default)
    {
        var root = await CallAsync("/cgi-bin/rad_user_info", null, ct).ConfigureAwait(false);

        if (Str(root, "error") != "ok") return new NetStatus(false);

        var sessionUser = Str(root, "user_name");
        return new NetStatus(
            Online: true,
            Username: sessionUser?.Split('@')[0],
            SessionUser: sessionUser,
            Ip: Str(root, "online_ip"),
            // 真名是 sum_seconds（校内实测 32 个字段里没有 online_time）
            OnlineSeconds: ParseLong(root, "sum_seconds") ?? ParseLong(root, "online_time") ?? 0,
            Bytes: ParseLong(root, "sum_bytes") ?? 0,
            Balance: Str(root, "user_balance"));
    }

    /// <summary>从门户首页的跳转地址里读 ac_id（多数学校是 1，写错必然认证失败）</summary>
    public async Task<string?> DetectAcIdAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.GetAsync(Portal + "/", ct).ConfigureAwait(false);
            var location = response.Headers.Location?.ToString() ?? "";
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            var match = AcIdPattern.Match(location);
            if (!match.Success) match = AcIdPattern.Match(body);

            var id = match.Success ? match.Groups[1].Value : null;
            Log?.Invoke($"detectAcId: http={(int)response.StatusCode} ac_id={id ?? "<未取到>"}");
            return id;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"detectAcId 失败：{ex.GetType().Name} {ex.Message}");
            return null;
        }
    }

    /// <summary>探测门户的「身份域」下拉；读不到返回 null（调用方退回兜底表）</summary>
    public async Task<IReadOnlyList<string>?> DetectDomainsAsync(string acId, CancellationToken ct = default)
    {
        try
        {
            var html = await _http.GetStringAsync($"{Portal}/srun_portal_pc?ac_id={acId}", ct)
                .ConfigureAwait(false);

            var domains = ParseDomains(html);
            Log?.Invoke($"detectDomains: ac_id={acId} domains=[{string.Join(", ", domains)}]");
            return domains.Count > 0 ? domains : null;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"detectDomains 失败：{ex.GetType().Name} {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 解析 `<select id="domain">` 里的 `<option value="N-@域">`。
    /// 带 `selected` 的门户默认项排最前（学生命中概率最高，也少一次失败尝试）。
    /// </summary>
    internal static List<string> ParseDomains(string html)
    {
        var select = DomainSelectPattern.Match(html);
        if (!select.Success) return [];

        var defaults = new List<string>();
        var rest = new List<string>();

        foreach (Match option in DomainOptionPattern.Matches(select.Groups[1].Value))
        {
            var value = option.Groups[1].Value;
            var at = value.IndexOf('@');
            if (at < 0) continue; // guestaccess 这类不是身份域

            var domain = value[at..];
            var isSelected = option.Groups[2].Value.Contains("selected", StringComparison.OrdinalIgnoreCase);

            if (defaults.Contains(domain) || rest.Contains(domain)) continue;
            (isSelected ? defaults : rest).Add(domain);
        }

        defaults.AddRange(rest);
        return defaults;
    }

    // ==================== 认证 ====================

    /// <summary>
    /// 登录。返回门户的 suc_msg（可能包含「已在线」提示）与命中的身份域。
    ///
    /// 只有 E2531（用户不存在）才换域重试，因为服务端有失败次数限制：
    /// 密码错 / 欠费 / 已在线都不值得重试，多试会触发 E2533 锁定。
    /// </summary>
    public async Task<CampusLoginResult> LoginAsync(
        string username, string password, string acId, string ip,
        IReadOnlyList<string>? domains = null, CancellationToken ct = default)
    {
        var explicitAccount = username.Contains('@');
        var candidates = explicitAccount ? [username] : (domains ?? FallbackDomains);

        ApiException? lastError = null;

        foreach (var domain in candidates)
        {
            // 门户把「输入框里的账号」和「下拉框里的域」拼起来发给服务端
            var full = explicitAccount ? username : username + domain;
            var root = await LoginOnceAsync(full, password, acId, ip, ct).ConfigureAwait(false);

            var error = Str(root, "error") ?? "";
            if (error == "ok")
            {
                var suc = Str(root, "suc_msg") ?? "";
                var message = suc.Contains("already_online", StringComparison.OrdinalIgnoreCase)
                    ? AlreadyOnline
                    : suc;
                return new CampusLoginResult(message, explicitAccount ? "" : domain);
            }

            Log?.Invoke($"login 被拒：error={error} ip={ip} ac_id={acId} body={root.GetRawText()}");

            var failure = new ApiException(-1, ErrorText(error, root));
            if (explicitAccount || ErrorCodeOf(root) != EcodeUserNotFound) throw failure;

            lastError = failure;
            Log?.Invoke($"login：{full} 不存在（E2531），换下一个身份域重试");
        }

        throw lastError ?? new ApiException(-1, "账号不存在");
    }

    public async Task<string> LogoutAsync(string sessionUser, string ip, string acId, CancellationToken ct = default)
    {
        var root = await CallAsync("/cgi-bin/srun_portal", new Dictionary<string, string>
        {
            ["action"] = "logout",
            ["username"] = sessionUser,
            ["ip"] = ip,
            ["ac_id"] = acId,
        }, ct).ConfigureAwait(false);

        var error = Str(root, "error") ?? "";
        if (error != "ok") throw new ApiException(-1, ErrorText(error, root));
        return Str(root, "suc_msg") ?? "";
    }

    /// <summary>
    /// 单次登录尝试（用户名已带身份域）。
    ///
    /// 拆出来是为了按域重试时**重新取 challenge** —— challenge 是一次性的（60 秒、一次一用），
    /// 复用直接失败。这里不抛业务异常：成功与否交给调用方看 error 字段。
    /// </summary>
    private async Task<JsonElement> LoginOnceAsync(string username, string password, string acId, string ip,
        CancellationToken ct)
    {
        var challenge = await ChallengeAsync(username, ip, ct).ConfigureAwait(false);

        // NCHU 是深澜 5.2.2，用 HMAC-MD5(challenge, 密码)
        var hmd5 = SrunCrypto.HmacMd5Hex(challenge, password);

        // info 里的 username 也要带域：服务端解出 info 后拿它去查 LDAP
        var info = SrunCrypto.SrunInfo(BuildInfoJson(username, password, ip, acId), challenge);

        // 拼接口令：每段前都带一次 challenge，顺序不能调
        var chksum = SrunCrypto.Sha1Hex(
            challenge + username + challenge + hmd5 + challenge + acId +
            challenge + ip + challenge + Ns + challenge + Type + challenge + info);

        return await CallAsync("/cgi-bin/srun_portal", new Dictionary<string, string>
        {
            ["action"] = "login",
            ["username"] = username,
            ["password"] = $"{{MD5}}{hmd5}",
            ["ac_id"] = acId,
            ["ip"] = ip,
            ["chksum"] = chksum,
            ["info"] = info,
            ["n"] = Ns,
            ["type"] = Type,
            // 桌面端也照抄 Android：服务端只把它当展示字段
            ["os"] = "Windows",
            ["name"] = "Windows",
            ["double_stack"] = "0",
        }, ct).ConfigureAwait(false);
    }

    private async Task<string> ChallengeAsync(string username, string ip, CancellationToken ct)
    {
        var root = await CallAsync("/cgi-bin/get_challenge", new Dictionary<string, string>
        {
            ["username"] = username,
            ["ip"] = ip,
        }, ct).ConfigureAwait(false);

        var error = Str(root, "error") ?? "";
        if (error != "ok")
        {
            Log?.Invoke($"get_challenge 被拒：error={error} ip={ip} body={root.GetRawText()}");
            throw new ApiException(-1, ErrorText(error, root));
        }

        // client_ip 是门户看到的来源地址；与本机取到的不一致，说明请求没从校园网出去
        var clientIp = Str(root, "client_ip");
        if (!string.IsNullOrEmpty(clientIp) && clientIp != ip)
        {
            Log?.Invoke($"警告：门户看到 {clientIp}，本机是 {ip} —— 可能不在同一网段");
        }

        // challenge 是后续所有签名的基础；拿不到它比什么都严重
        return Str(root, "challenge") ?? throw new ApiException(-1, "门户没有返回 challenge");
    }

    /// <summary>
    /// `info` 的明文 JSON。**键序必须固定**（username/password/ip/acid/enc_ver），
    /// 因为整串会被加密后当签名参数，服务端按这个顺序解。
    /// </summary>
    internal static string BuildInfoJson(string username, string password, string ip, string acId) =>
        "{\"username\":\"" + Escape(username) +
        "\",\"password\":\"" + Escape(password) +
        "\",\"ip\":\"" + Escape(ip) +
        "\",\"acid\":\"" + Escape(acId) +
        "\",\"enc_ver\":\"" + EncVer + "\"}";

    private static string Escape(string text) => text
        .Replace("\\", "\\\\")
        .Replace("\"", "\\\"");

    // ==================== 请求与解析 ====================

    private async Task<JsonElement> CallAsync(string path, IReadOnlyDictionary<string, string>? parameters,
        CancellationToken ct)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var query = new StringBuilder($"?callback=jsonp_{ts}");

        if (parameters is not null)
        {
            foreach (var (key, value) in parameters)
            {
                query.Append('&').Append(Uri.EscapeDataString(key))
                    .Append('=').Append(Uri.EscapeDataString(value ?? ""));
            }
        }

        query.Append("&_=").Append(ts);

        string text;
        try
        {
            using var response = await _http.GetAsync(Portal + path + query, ct).ConfigureAwait(false);
            text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            Log?.Invoke($"call {path} 失败：{ex.GetType().Name} {ex.Message}");
            throw new ApiException(-1, "未连接校园网（门户 10.1.88.4 不可达）", ex.Message);
        }
        catch (TaskCanceledException)
        {
            throw new ApiException(-1, "门户响应超时，请确认已在校园网内");
        }

        return Unwrap(text);
    }

    /// <summary>剥掉 `jsonp_123({...})` 外壳；也兼容服务端直接回纯 JSON</summary>
    private static JsonElement Unwrap(string body)
    {
        var start = body.IndexOf('{');
        var end = body.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new ApiException(-1, $"门户返回的数据无法解析：{Truncate(body)}", body);
        }

        try
        {
            using var doc = JsonDocument.Parse(body[start..(end + 1)]);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ApiException(-1, $"门户返回的数据不是合法 JSON：{Truncate(body)}", body);
        }
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];

    private static string? Str(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static long? ParseLong(JsonElement element, string name) =>
        long.TryParse(Str(element, name), out var value) ? value : null;

    private static string ErrorText(string error, JsonElement root)
    {
        var detail = Str(root, "error_msg")?.Trim();
        var code = (detail is { Length: > 0 } && detail != "ok"
                        ? ErrorCodePattern.Match(detail).Value
                        : ErrorCodePattern.Match(error).Value)
            .ToUpperInvariant();

        if (code.Length > 0 && ErrorMessages.TryGetValue(code, out var message)) return message;

        if (error.Equals("challenge_expired", StringComparison.OrdinalIgnoreCase))
        {
            return "认证挑战已过期（60 秒一次性），请重试";
        }

        var raw = detail ?? Str(root, "suc_msg") ?? Str(root, "msg");
        return string.IsNullOrWhiteSpace(raw)
            ? $"认证失败（{error}）"
            : raw;
    }

    /// <summary>从门户响应里取 `E####`：顶层 ecode 字段与 error_msg 里都可能出现</summary>
    private static string? ErrorCodeOf(JsonElement root)
    {
        var direct = Str(root, "ecode")?.Trim();
        if (!string.IsNullOrEmpty(direct)) return direct.ToUpperInvariant();

        var detail = Str(root, "error_msg");
        if (string.IsNullOrEmpty(detail)) return null;

        var match = ErrorCodePattern.Match(detail);
        return match.Success ? match.Value.ToUpperInvariant() : null;
    }
}
