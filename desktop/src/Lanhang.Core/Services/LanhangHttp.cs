using System.Text;

namespace Lanhang.Core.Services;

/// <summary>业务异常：带服务端 code，UI 层据此显示「账号不存在」这类具体文案</summary>
public sealed class ApiException : Exception
{
    public ApiException(int code, string message, string? rawBody = null) : base(message)
    {
        Code = code;
        RawBody = rawBody;
    }

    public int Code { get; }
    public string? RawBody { get; }
}

public sealed record HttpResult(int Status, string Body, Uri FinalUri)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>
/// 网络层。对应 engine 的 net/ApiClient.kt。
///
/// 与 OkHttp 版本的差异只有实现方式，行为刻意保持一致：
/// - **手动处理重定向**：握手就是靠 302 从 go.nchu.edu.cn 跳到 miniapp 的，
///   而 Set-Cookie 出现在中间那一跳上；交给 HttpClientHandler 自动跳转就看不到它了。
/// - **每个 URL 现场算 Cookie 头**（而不是用 CookieContainer），这样「只清 miniapp 域」可控。
/// - 每次响应都把 Set-Cookie 收进 jar，包括 302。
/// </summary>
public sealed class LanhangHttp
{
    public const string BaseUrl = "https://nginx-1.app.nchu.edu.cn";
    public const string ApiPrefix = "/api";
    public const string MiniappBase = "http://miniapp.app.nchu.edu.cn";
    public const string HandshakeUrl = "http://go.nchu.edu.cn/?id=78&state=/schedule";

    /// <summary>
    /// UA 指纹：抄自官方 RceWebViewActivity 的拼接规则，miniapp 侧按它识别客户端。
    /// 换机器也**不要**改成 Windows——服务端没校验，但改了没有任何好处。
    /// </summary>
    public const string UserAgent =
        "Mozilla/5.0 (Linux; Android 16; 23116PN5BC Build/BP2A.250605.031.A3) " +
        "AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/153.0.8010.36 " +
        "Mobile Safari/537.36 NchuApp/1.0.14 NetType/WIFI MicroMessenger/8.0.47.2560";

    private readonly HttpClient _client;

    public LanhangHttp(CookieJar cookies)
    {
        Cookies = cookies;
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            UseCookies = false, // 我们自己管
        };
        _client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        _client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
    }

    public CookieJar Cookies { get; }

    /// <summary>调试日志出口（接 UI 的日志面板 / 控制台）</summary>
    public Action<string>? Log { get; set; }

    public Task<HttpResult> GetAsync(string url, bool withCookie = true,
        IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, url, null, withCookie, headers, ct);

    public Task<HttpResult> PostJsonAsync(string url, string json, bool withCookie = true,
        IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, url, json, withCookie, headers, ct);

    public Task<HttpResult> DeleteAsync(string url, bool withCookie = true,
        IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, url, null, withCookie, headers, ct);

    public async Task<HttpResult> SendAsync(
        HttpMethod method,
        string url,
        string? json,
        bool withCookie,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct)
    {
        var uri = new Uri(url);
        var body = json;

        for (var hop = 0; hop < 6; hop++)
        {
            using var request = new HttpRequestMessage(method, uri);

            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            if (headers is not null)
            {
                foreach (var (key, value) in headers)
                {
                    if (key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                    {
                        request.Headers.TryAddWithoutValidation(key, value);
                    }
                    else
                    {
                        request.Headers.TryAddWithoutValidation(key, value);
                    }
                }
            }

            if (withCookie)
            {
                var cookie = Cookies.HeaderFor(uri);
                if (!string.IsNullOrEmpty(cookie))
                {
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                }
            }

            using var response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);

            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                Cookies.StoreFromResponse(uri, setCookies);
                foreach (var c in setCookies)
                {
                    Log?.Invoke($"SET {uri} <- {c.Split(';')[0]}");
                }
            }

            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
                Log?.Invoke($"REDIRECT {status} {uri} -> {next}");
                uri = next;
                method = HttpMethod.Get;
                body = null;
                continue;
            }

            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Log?.Invoke($"{status} {uri} ({text.Length} bytes)");
            return new HttpResult(status, text, uri);
        }

        throw new ApiException(-1, "重定向次数过多（握手失败）");
    }
}
