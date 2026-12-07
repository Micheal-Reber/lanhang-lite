namespace Lanhang.Core.Services;

/// <summary>
/// 课表/成绩所在的 miniapp 站点。对应 engine 的 net/MiniappApi.kt。
///
/// 两个坑必须保留：
/// 1. `GetSchedule` 返回的是**该周展开**的课程，不是全量课表 —— 必须按周请求、按周缓存；
/// 2. 会话失效时服务端仍返 200 但 **body 为空**，此时要「只清 miniapp 域 → 重新握手 → 重试一次」。
///    清理范围一定要限定在 miniapp：全清会把统一身份的 RCESESSIONID 一起删掉。
/// </summary>
public sealed class MiniappApi
{
    private readonly LanhangHttp _http;
    private readonly Session _session;
    private readonly RceApi _rce;

    public MiniappApi(LanhangHttp http, Session session, RceApi rce)
    {
        _http = http;
        _session = session;
        _rce = rce;
    }

    /// <summary>走 go.nchu.edu.cn 网关换 miniapp 会话</summary>
    public async Task<bool> HandshakeAsync(CancellationToken ct = default)
    {
        if (!Jwt.IsFresh(_session.LdapToken))
        {
            try
            {
                var refreshed = await _rce.GetLdapTokenAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(refreshed))
                {
                    _session.LdapToken = refreshed;
                }
            }
            catch (Exception ex)
            {
                _http.Log?.Invoke($"刷新 ldapToken 失败：{ex.Message}");
            }
        }

        var headers = new Dictionary<string, string>
        {
            ["User-Agent"] = LanhangHttp.UserAgent,
            ["Token"] = _session.LdapToken,
            ["Version"] = Session.AppVersion,
            ["DeviceID"] = _session.DeviceId,
        };

        var response = await _http
            .GetAsync(LanhangHttp.HandshakeUrl, withCookie: true, headers, ct)
            .ConfigureAwait(false);

        // 成功判据不是「302 到了」，而是最终 2xx 且没落到错误页
        return response.IsSuccess
               && !response.Body.Contains("身份鉴权失败", StringComparison.Ordinal)
               && !response.Body.Contains("Error.aspx", StringComparison.Ordinal);
    }

    public Task<string> GetScheduleRawAsync(int? week, CancellationToken ct = default)
    {
        var url = week is null
            ? $"{LanhangHttp.MiniappBase}/api/common?method=GetSchedule"
            : $"{LanhangHttp.MiniappBase}/api/common?method=GetSchedule&week={week}";
        return FetchCommonAsync(url, $"schedule_w{week?.ToString() ?? "cur"}", ct);
    }

    public Task<string> GetXnxqListRawAsync(CancellationToken ct = default)
        => FetchCommonAsync($"{LanhangHttp.MiniappBase}/api/common?method=GetXnxqList", "xnxq_list", ct);

    public Task<string> GetStudentScoreRawAsync(string termId, CancellationToken ct = default)
        => FetchCommonAsync(
            $"{LanhangHttp.MiniappBase}/api/common?method=GetStudentScore&xnxqId={Uri.EscapeDataString(termId)}",
            $"score_{termId}", ct);

    private async Task<string> FetchCommonAsync(string url, string dumpName, CancellationToken ct)
    {
        var body = await FetchOnceAsync(url, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(body))
        {
            _http.Log?.Invoke($"{dumpName} 返回空 body，重新握手后重试");
            _http.Cookies.ClearMatching("miniapp");

            if (!await HandshakeAsync(ct).ConfigureAwait(false))
            {
                throw new ApiException(-1, "课表服务登录失败（会话建立不上，通常是校园网不可达或令牌失效）");
            }

            body = await FetchOnceAsync(url, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                throw new ApiException(-1, "课表服务返回空数据（重试后仍为空）");
            }
        }

        return body;
    }

    private async Task<string> FetchOnceAsync(string url, CancellationToken ct)
    {
        var response = await _http.GetAsync(url, withCookie: true, new Dictionary<string, string>
        {
            ["User-Agent"] = LanhangHttp.UserAgent,
        }, ct).ConfigureAwait(false);

        if (!response.IsSuccess)
        {
            throw new ApiException(response.Status, $"课表服务返回 HTTP {response.Status}");
        }

        return response.Body;
    }
}
