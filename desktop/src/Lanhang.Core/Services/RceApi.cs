using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Lanhang.Core.Models;
namespace Lanhang.Core.Services;

/// <summary>
/// 主 API（`https://nginx-1.app.nchu.edu.cn/api`）。对应 engine 的 net/RceApi.kt。
///
/// 只搬桌面端用得到的部分：登录、配置、LDAP 令牌、登录态探测。
/// 成员录 / 好友 / 群 这些私信相关接口没有搬 —— 桌面端不做 IM。
/// </summary>
public sealed class RceApi
{
    private readonly LanhangHttp _http;
    private readonly Session _session;

    public RceApi(LanhangHttp http, Session session)
    {
        _http = http;
        _session = session;
    }

    private string Url(string path) => LanhangHttp.BaseUrl + LanhangHttp.ApiPrefix + path;

    /// <summary>取 `result` 原始 JSON；失败按业务码抛</summary>
    public async Task<JsonElement?> GetResultAsync(string path, bool withCookie = true,
        CancellationToken ct = default)
    {
        var result = await _http.GetAsync(Url(path), withCookie, null, ct).ConfigureAwait(false);
        return Unwrap(result.Body, path, result.Status);
    }

    public async Task<JsonElement?> PostResultAsync(string path, string json, bool withCookie = true,
        CancellationToken ct = default)
    {
        var result = await _http.PostJsonAsync(Url(path), json, withCookie, null, ct).ConfigureAwait(false);
        return Unwrap(result.Body, path, result.Status);
    }

    private static JsonElement? Unwrap(string body, string path, int status)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ApiException(status, $"接口返回空 body（{path}）", body);
        }

        ApiEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<ApiEnvelope>(body, RceJson.Options);
        }
        catch (Exception)
        {
            throw new ApiException(-1, $"响应不是合法 JSON：{Truncate(body)}", body);
        }

        if (envelope is null)
        {
            throw new ApiException(-1, $"响应解析为空：{Truncate(body)}", body);
        }

        if (envelope.Code != 10000)
        {
            var msg = string.IsNullOrWhiteSpace(envelope.Msg) ? $"请求失败（code={envelope.Code}）" : envelope.Msg;
            throw new ApiException(envelope.Code ?? -1, msg, Truncate(body));
        }

        // result 可能是 null / 缺失，调用方自己判断
        if (envelope.Result is null || envelope.Result.Value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return envelope.Result;
    }

    public async Task<T?> GetAsync<T>(string path, CancellationToken ct = default)
    {
        var element = await GetResultAsync(path, true, ct).ConfigureAwait(false);
        if (element is null) return default;
        return element.Value.Deserialize<T>(RceJson.Options);
    }

    /// <summary>成员批量：按 staffId 取姓名 / 头像 / 院系（工作圈时间线里的动态作者需要）。</summary>
    /// <summary>单个人员详情（个人资料页用：学号、班级、班主任）</summary>
    public Task<StaffDetail?> StaffDetailAsync(string staffId, CancellationToken ct = default)
        => GetAsync<StaffDetail>("/staffs/" + Uri.EscapeDataString(staffId), ct);

    public async Task<List<StaffInfo>> StaffsBatchAsync(IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        var payload = new JsonObject();
        var array = new JsonArray();
        foreach (var id in ids)
        {
            array.Add(JsonValue.Create(id));
        }
        payload["ids"] = array;

        var element = await PostResultAsync("/staffs/batch", payload.ToJsonString(), true, ct)
            .ConfigureAwait(false);
        if (element is null)
        {
            return new List<StaffInfo>();
        }

        var root = element.Value;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var dataEl))
        {
            return dataEl.Deserialize<List<StaffInfo>>(RceJson.Options) ?? new List<StaffInfo>();
        }

        return new List<StaffInfo>();
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];

    /// <summary>
    /// token 类接口：`{"code":10000,"result":"字符串"}`。
    /// 用 RawTokenEnvelope 单独解析 —— 用 ApiEnvelope 会因为 result 是字符串而失败。
    /// </summary>
    public async Task<string?> GetTokenStringAsync(string path, CancellationToken ct = default)
    {
        var response = await _http.GetAsync(Url(path), true, null, ct).ConfigureAwait(false);
        RawTokenEnvelope? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<RawTokenEnvelope>(response.Body, RceJson.Options);
        }
        catch (Exception)
        {
            throw new ApiException(-1, $"响应不是合法 JSON：{Truncate(response.Body)}", response.Body);
        }

        if (parsed is null || parsed.Code != 10000)
        {
            throw new ApiException(parsed?.Code ?? -1, "请求失败（token 接口）", Truncate(response.Body));
        }

        return parsed.Result;
    }

    public Task<ConfigInfo?> ConfigurationAllAsync(CancellationToken ct = default)
        => GetAsync<ConfigInfo>("/configuration/all", ct);

    /// <summary>登录。密码必须先 RSA 加密，明文服务端不认</summary>
    public async Task<LoginInfo> LoginAsync(string username, string password, string deviceId,
        CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["username"] = username,
            ["password"] = Security.EncryptPassword(password),
            ["agent"] = new JsonObject
            {
                ["platform"] = "Android",
                ["device_id"] = deviceId,
            },
            ["status"] = "online",
            ["device_info"] = new JsonObject
            {
                ["app_version"] = "0.1.0",
                ["app_version_code"] = 1,
                ["app_language"] = "zh-CN",
                ["os_version"] = Environment.OSVersion.Version.ToString(),
                ["device_name"] = "Windows",
                ["device_model"] = "PC",
                ["network"] = "WIFI",
                ["timezone"] = TimeZoneInfo.Local.Id,
                ["operator"] = "",
                ["imei"] = deviceId,
                ["package_name"] = "com.lanhang.desktop",
            },
        };

        var element = await PostResultAsync("/user/security_login", payload.ToJsonString(),
            withCookie: false, ct).ConfigureAwait(false);

        if (element is null)
        {
            throw new ApiException(-1, "登录响应没有 result");
        }

        var info = element.Value.Deserialize<LoginInfo>(RceJson.Options)
                   ?? throw new ApiException(-1, "登录响应解析失败");

        _session.Token = info.Token ?? "";
        _session.UserId = info.Staff?.Id ?? "";
        _session.Name = info.Staff?.Name ?? "";
        _session.Username = username;
        _session.AvatarUrl = info.Staff?.PortraitBigUrl ?? info.Staff?.PortraitUrl ?? "";
        // 发布工作圈动态要带 org_ids（= 所属公司）
        _session.CompanyId = info.Staff?.CompanyId ?? "";
        _session.AvatarFetchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (string.IsNullOrEmpty(_session.Token))
        {
            throw new ApiException(-1, "登录成功但没有拿到 token");
        }

        return info;
    }

    /// <summary>图片上传令牌（工作圈发图要用）</summary>
    public Task<MediaUploadToken?> GetImageUploadTokenAsync(CancellationToken ct = default)
        => GetAsync<MediaUploadToken>("/user/get_image_token", ct);

    public Task<string?> GetLdapTokenAsync(CancellationToken ct = default)
        => GetTokenStringAsync("/apps/getLdapToken", ct);

    /// <summary>登录态探测：失败说明会话已失效</summary>
    public async Task<bool> ProbeLoginAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_session.UserId)) return false;
        try
        {
            await GetResultAsync($"/user/refreshUserByDel/{_session.UserId}", withCookie: false, ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>
    /// 从登录下发的 Cookie 里取会话值。融云圈那套鉴权要用它；
    /// 桌面端暂时只用于诊断，但保留实现以免以后接工作圈时又踩 path=/api 的坑。
    /// </summary>
    public string? SessionCookieValue() => _http.Cookies.FirstSessionCookieValue(LanhangHttp.BaseUrl);

    public static string BaseUrlForDisplay => new StringBuilder(LanhangHttp.BaseUrl)
        .Replace("https://", "")
        .ToString();
}
