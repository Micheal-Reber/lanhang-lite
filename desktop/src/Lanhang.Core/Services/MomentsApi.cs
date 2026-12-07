using System.Text.Json;
using System.Text.Json.Nodes;
using Lanhang.Core.Models;

namespace Lanhang.Core.Services;

/// <summary>
/// 融云圈（工作圈）接口。对应 engine 的 net/MomentsApi.kt。
///
/// 协议要点（实测记录）：
/// - 成功码 **20000**（主 API /api 的是 10000，两套不同，别混）；`20003` = auth 过期。
/// - 鉴权：`POST /moments/api/user/auth`，body `{"cookie":"<RCESESSIONID>","user_id":"<staff.id>"}`，
///   拿 `result.authorization` 后，后续点赞 / 评论 / 删除都带 `Authorization` 头。
/// - 时间线：`GET /moments/api/timeline?from_feed_id=&size=` → feed_ids；
///   正文批量 `POST /moments/api/feed/batch?with_comments=true&comment_size=50&with_likes=true&like_size=50` body `{"ids":[...]}`。
/// - 互动：`POST /moments/api/like`、`DELETE /moments/api/like/{feedId}`、
///   `POST /moments/api/comment`、`DELETE /moments/api/comment/{feedId}/{commentId}`、
///   `DELETE /moments/api/feed/{feedId}`。
/// </summary>
public sealed class MomentsApi
{
    private const int SuccessCode = 20000;

    /// <summary>authorization 过期：清掉重取一次</summary>
    private const int AuthExpiredCode = 20003;

    private readonly LanhangHttp _http;
    private readonly Session _session;
    private string? _authorization;

    public MomentsApi(LanhangHttp http, Session session)
    {
        _http = http;
        _session = session;
    }

    private string MomentsBase => LanhangHttp.BaseUrl + "/moments/api";

    // ------------------------------------------------------------------ auth

    /// <summary>确保拿到工作圈鉴权 token；拿不到就重新换（`20003` = auth 过期）。</summary>
    public async Task<string> EnsureAuthorizedAsync(CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(_authorization))
        {
            return _authorization;
        }

        var cookie = _http.Cookies.FirstSessionCookieValue(LanhangHttp.BaseUrl) ?? "";
        var payload = new JsonObject
        {
            ["cookie"] = cookie,
            ["user_id"] = _session.UserId,
        };

        var response = await _http.PostJsonAsync(
            MomentsBase + "/user/auth",
            payload.ToJsonString(),
            withCookie: true,
            headers: null,
            ct: ct)
            .ConfigureAwait(false);

        var envelope = ParseEnvelope(response.Body);
        if (envelope.Code != SuccessCode)
        {
            throw new ApiException(envelope.Code ?? -1, envelope.Msg ?? "工作圈鉴权失败", Truncate(response.Body));
        }

        if (envelope.Result is null || envelope.Result.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ApiException(-1, "工作圈鉴权未返回 authorization");
        }

        if (!envelope.Result.Value.TryGetProperty("authorization", out var authEl))
        {
            throw new ApiException(-1, "工作圈鉴权未返回 authorization");
        }

        _authorization = authEl.ValueKind == JsonValueKind.String ? authEl.GetString() : null;
        if (string.IsNullOrEmpty(_authorization))
        {
            throw new ApiException(-1, "工作圈鉴权为空");
        }

        return _authorization;
    }

    // ------------------------------------------------------------------ timeline

    /// <summary>拉时间线。传 `fromFeedId`（上一页最后一条的 feed_id）翻页；不传为刷新。</summary>
    public Task<List<string>> GetTimeLineAsync(string? fromFeedId, int size = 10,
        CancellationToken ct = default)
        => FetchTimeLineAsync(fromFeedId, size, allowAuthRetry: true, ct);

    /// <summary>
    /// 时间线实际实现。
    ///
    /// 🔴 两个必须踩过的点（2026-12-07 用真实会话验证）：
    /// 1. **必须带 `Authorization` 头**，否则服务端回 `20008 req lack required header authorization`；
    ///    而 token 来自 `POST /moments/api/user/auth`（拿 RCESESSIONID 换），
    ///    所以这里要先 <see cref="EnsureAuthorizedAsync"/>。
    /// 2. 成功的 `result` 是**对象** `{"feed_ids":[...]}`，不是数组 ——
    ///    按数组解析会报「返回不是 feed_ids 数组」，即使鉴权完全正常。
    /// </summary>
    private async Task<List<string>> FetchTimeLineAsync(string? fromFeedId, int size, bool allowAuthRetry,
        CancellationToken ct, string? userId = null)
    {
        var auth = await EnsureAuthorizedAsync(ct).ConfigureAwait(false);

        // 全局时间线是 /timeline；某个人的是 /timeline/{userId}（同一套响应结构）
        var url = MomentsBase + "/timeline";
        if (!string.IsNullOrWhiteSpace(userId))
        {
            url += "/" + Uri.EscapeDataString(userId);
        }

        url += "?size=" + Math.Clamp(size, 1, 50);
        if (!string.IsNullOrEmpty(fromFeedId))
        {
            url += "&from_feed_id=" + Uri.EscapeDataString(fromFeedId);
        }

        var response = await _http.GetAsync(url, true, AuthHeaders(), ct).ConfigureAwait(false);
        var envelope = ParseEnvelope(response.Body);

        if (envelope.Code == AuthExpiredCode && allowAuthRetry)
        {
            // token 过期：清掉重取一次，别把「过期」当「没数据」报给用户
            _authorization = null;
            return await FetchTimeLineAsync(fromFeedId, size, allowAuthRetry: false, ct, userId)
                .ConfigureAwait(false);
        }

        if (envelope.Code != SuccessCode)
        {
            throw new ApiException(envelope.Code ?? -1,
                envelope.Msg ?? "工作圈时间线请求失败", Truncate(response.Body));
        }

        if (envelope.Result is null)
        {
            throw new ApiException(-1, "工作圈时间线返回空 result");
        }

        var result = envelope.Result.Value;
        var ids = new List<string>();

        // 正常形状：{"feed_ids":["..."]}；也兼容直接给数组的实现
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("feed_ids", out var feedIds) &&
            feedIds.ValueKind == JsonValueKind.Array)
        {
            foreach (var id in feedIds.EnumerateArray())
            {
                if (id.ValueKind == JsonValueKind.String)
                {
                    ids.Add(id.GetString() ?? "");
                }
            }
        }
        else if (result.ValueKind == JsonValueKind.Array)
        {
            foreach (var id in result.EnumerateArray())
            {
                if (id.ValueKind == JsonValueKind.String)
                {
                    ids.Add(id.GetString() ?? "");
                }
            }
        }
        else
        {
            throw new ApiException(-1, "工作圈时间线返回结构不认识", Truncate(response.Body));
        }

        _ = auth; // 仅为强调「必须先鉴权」，值本身由 AuthHeaders() 取
        return ids;
    }

    /// <summary>
    /// 指定用户的时间线（「我的动态」/ 他人主页）。
    /// 官方端点是 `GET /timeline/{userId}?from_feed_id=&size=`，响应结构与全局时间线一致。
    /// </summary>
    public Task<List<string>> GetUserTimeLineAsync(string userId, string? fromFeedId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId)) return Task.FromResult(new List<string>());
        return FetchTimeLineAsync(fromFeedId, 10, allowAuthRetry: true, ct, userId);
    }

    /// <summary>单条动态（详情页 / 评论回刷）</summary>
    public async Task<MomentFeed?> GetFeedAsync(string feedId, CancellationToken ct = default)
    {
        await EnsureAuthorizedAsync(ct).ConfigureAwait(false);

        var url = MomentsBase + "/feed/" + Uri.EscapeDataString(feedId) +
                  "?with_comments=true&comment_size=10000&with_likes=true&like_size=10000";
        var response = await _http.GetAsync(url, true, AuthHeaders(), ct).ConfigureAwait(false);
        var envelope = ParseEnvelope(response.Body);
        if (envelope.Code != SuccessCode)
        {
            throw new ApiException(envelope.Code ?? -1,
                envelope.Msg ?? "工作圈动态加载失败", Truncate(response.Body));
        }

        if (envelope.Result is null || envelope.Result.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return envelope.Result.Value.Deserialize<MomentFeed>(RceJson.Options);
    }

    /// <summary>批量取动态正文。一次最多 ~50 条（服务端限制）。</summary>
    public async Task<List<MomentFeed>> GetFeedsAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        // 与时间线同理：没有 authorization 头时服务端一律 20008，先确保拿到
        await EnsureAuthorizedAsync(ct).ConfigureAwait(false);

        var payload = new JsonObject();
        var array = new JsonArray();
        foreach (var id in ids)
        {
            array.Add(JsonValue.Create(id));
        }
        payload["ids"] = array;

        var response = await _http.PostJsonAsync(
            MomentsBase + "/feed/batch?with_comments=true&comment_size=1000&with_likes=true&like_size=1000",
            payload.ToJsonString(),
            withCookie: true,
            headers: AuthHeaders(),
            ct: ct)
            .ConfigureAwait(false);

        var envelope = ParseEnvelope(response.Body);
        if (envelope.Code != SuccessCode)
        {
            throw new ApiException(envelope.Code ?? -1, envelope.Msg ?? "工作圈动态加载失败", Truncate(response.Body));
        }

        if (envelope.Result is null || envelope.Result.Value.ValueKind != JsonValueKind.Array)
        {
            throw new ApiException(-1, "工作圈动态加载返回不是数组");
        }

        var feeds = new List<MomentFeed>();
        foreach (var e in envelope.Result.Value.EnumerateArray())
        {
            feeds.Add(e.Deserialize<MomentFeed>(RceJson.Options) ?? new MomentFeed());
        }

        return feeds;
    }

    // ------------------------------------------------------------------ 发布

    /// <summary>
    /// 发布动态。`POST /moments/api/feed`，body：
    /// `{"type":0|1|2,"content":"{\"media\":[...],\"text\":\"...\"}","org_ids":["<companyId>"]}`。
    ///
    /// `type`：0 = 纯文字、1 = 纯图片、2 = 图文。`content` 是**字符串**不是对象。
    /// </summary>
    public async Task<string?> PublishFeedAsync(string text, IReadOnlyList<PublishedMedia>? media = null,
        CancellationToken ct = default)
    {
        var mediaList = media ?? [];
        if (string.IsNullOrWhiteSpace(text) && mediaList.Count == 0)
        {
            throw new ApiException(-3, "内容不能为空");
        }

        await EnsureAuthorizedAsync(ct).ConfigureAwait(false);

        // 键序固定为 media、text（与官方一致；服务端按这个顺序解 content）
        var content = JsonSerializer.Serialize(new PublishedContent
        {
            Media = mediaList.ToList(),
            Text = text ?? "",
        }, RceJson.Options);

        var type = mediaList.Count > 0 && !string.IsNullOrWhiteSpace(text) ? 2
            : mediaList.Count > 0 ? 1
            : 0;

        var orgIds = new JsonArray();
        if (!string.IsNullOrWhiteSpace(_session.CompanyId))
        {
            orgIds.Add(JsonValue.Create(_session.CompanyId));
        }

        var payload = new JsonObject
        {
            ["type"] = type,
            ["content"] = content,
            ["org_ids"] = orgIds,
        };

        var response = await _http.PostJsonAsync(MomentsBase + "/feed", payload.ToJsonString(),
            true, AuthHeaders(), ct).ConfigureAwait(false);

        var envelope = ParseEnvelope(response.Body);
        if (envelope.Code != SuccessCode)
        {
            throw new ApiException(envelope.Code ?? -1, envelope.Msg ?? "发布失败", Truncate(response.Body));
        }

        if (envelope.Result is null || envelope.Result.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return envelope.Result.Value.TryGetProperty("feed_id", out var feedId) &&
               feedId.ValueKind == JsonValueKind.String
            ? feedId.GetString()
            : null;
    }

    // ------------------------------------------------------------------ 互动消息

    /// <summary>
    /// 互动消息（谁赞了 / 谁评论了）。`GET /moments/api/message/history?from_message_id=&size=`。
    ///
    /// 🔴 `result` 是**裸数组**，不是 `{data:[...]}`。
    /// </summary>
    public Task<List<InteractionMessage>> GetHistoryMessagesAsync(string? fromMessageId, int size = 20,
        CancellationToken ct = default)
        => FetchMessagesAsync("/message/history?from_message_id=" +
                              Uri.EscapeDataString(fromMessageId ?? "") + "&size=" + size, ct);

    /// <summary>服务端认为未读的那批互动（只用于打红点）</summary>
    public Task<List<InteractionMessage>> GetUnreadMessagesAsync(CancellationToken ct = default)
        => FetchMessagesAsync("/message/unread", ct);

    private async Task<List<InteractionMessage>> FetchMessagesAsync(string path, CancellationToken ct)
    {
        await EnsureAuthorizedAsync(ct).ConfigureAwait(false);

        var response = await _http.GetAsync(MomentsBase + path, true, AuthHeaders(), ct).ConfigureAwait(false);
        var envelope = ParseEnvelope(response.Body);

        if (envelope.Code != SuccessCode)
        {
            throw new ApiException(envelope.Code ?? -1, envelope.Msg ?? "互动消息加载失败", Truncate(response.Body));
        }

        if (envelope.Result is null) return [];

        var result = envelope.Result.Value;

        // 裸数组；兼容 {data:[...]} 形态
        if (result.ValueKind == JsonValueKind.Array)
        {
            return result.Deserialize<List<InteractionMessage>>(RceJson.Options) ?? [];
        }

        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("data", out var dataEl) &&
            dataEl.ValueKind == JsonValueKind.Array)
        {
            return dataEl.Deserialize<List<InteractionMessage>>(RceJson.Options) ?? [];
        }

        return [];
    }

    // ------------------------------------------------------------------ actions

    public Task LikeAsync(string feedId, CancellationToken ct = default)
        => SendJsonAsync("/like", new JsonObject { ["feed_id"] = feedId }, ct);

    public Task CancelLikeAsync(string feedId, CancellationToken ct = default)
        => SendDeleteAsync("/like/" + feedId, ct);

    public Task AddCommentAsync(string feedId, string content, string? replyTo, CancellationToken ct = default)
    {
        var payload = new JsonObject
        {
            ["feed_id"] = feedId,
            ["type"] = 0,
            ["content"] = content,
            ["reply_to"] = replyTo ?? "",
        };
        return SendJsonAsync("/comment", payload, ct);
    }

    public Task DeleteCommentAsync(string feedId, string commentId, CancellationToken ct = default)
        => SendDeleteAsync("/comment/" + feedId + "/" + commentId, ct);

    public Task DeleteFeedAsync(string feedId, CancellationToken ct = default)
        => SendDeleteAsync("/feed/" + feedId, ct);

    private Task SendJsonAsync(string path, JsonObject payload, CancellationToken ct)
        => SendCoreAsync(HttpMethod.Post, MomentsBase + path, payload.ToJsonString(), ct);

    private Task SendDeleteAsync(string path, CancellationToken ct)
        => SendCoreAsync(HttpMethod.Delete, MomentsBase + path, string.Empty, ct);

    private async Task SendCoreAsync(HttpMethod method, string url, string json, CancellationToken ct)
    {
        HttpResult response = method == HttpMethod.Post
            ? await _http.PostJsonAsync(url, json, true, AuthHeaders(), ct: ct).ConfigureAwait(false)
            : await _http.DeleteAsync(url, true, AuthHeaders(), ct).ConfigureAwait(false);
        var envelope = ParseEnvelope(response.Body);
        if (envelope.Code != SuccessCode)
        {
            throw new ApiException(envelope.Code ?? -1, envelope.Msg ?? "工作圈操作失败", Truncate(response.Body));
        }
    }

    private System.Collections.Generic.IReadOnlyDictionary<string, string> AuthHeaders()
    {
        var headers = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(_authorization))
        {
            headers["Authorization"] = _authorization;
        }
        return headers;
    }

    private static MomentsEnvelope ParseEnvelope(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ApiException(-1, "工作圈接口返回空 body", body);
        }

        MomentsEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<MomentsEnvelope>(body, RceJson.Options);
        }
        catch (Exception)
        {
            throw new ApiException(-1, "工作圈响应解析失败", Truncate(body));
        }

        if (envelope is null)
        {
            throw new ApiException(-1, "工作圈响应解析为空", Truncate(body));
        }

        return envelope;
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];

    private sealed class PublishedContent
    {
        [System.Text.Json.Serialization.JsonPropertyName("media")]
        public List<PublishedMedia> Media { get; init; } = [];
        [System.Text.Json.Serialization.JsonPropertyName("text")] public string Text { get; init; } = "";
    }
}
