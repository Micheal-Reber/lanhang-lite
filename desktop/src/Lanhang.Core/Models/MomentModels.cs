using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lanhang.Core.Models;

/// <summary>
/// 融云圈（工作圈）一条动态（feed）。对应 `POST /moments/api/feed/batch` 等接口的返回元素。
/// </summary>
public sealed class MomentFeed
{
    [JsonPropertyName("feed_id")] public string? FeedId { get; set; }
    [JsonPropertyName("user_id")] public string? UserId { get; set; }
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("likes")] public List<LikeEntry>? Likes { get; set; }
    [JsonPropertyName("comments")] public List<CommentEntry>? Comments { get; set; }
    [JsonPropertyName("like_count")] public int? LikeCount { get; set; }
}

/// <summary>
/// 动态 `content` 字段的解析：它是一段**JSON 字符串**，里面才是 text / media。
/// 老数据可能不是 JSON，此时整串当正文。
/// </summary>
public static class FeedContentParser
{
    public static string Text(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return "";

        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                   root.TryGetProperty("text", out var textEl) &&
                   textEl.ValueKind == JsonValueKind.String
                ? textEl.GetString() ?? ""
                : "";
        }
        catch
        {
            return content;
        }
    }

    public static List<string> Media(string? content)
    {
        var urls = new List<string>();
        if (string.IsNullOrWhiteSpace(content)) return urls;

        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("media", out var mediaEl) ||
                mediaEl.ValueKind != JsonValueKind.Array)
            {
                return urls;
            }

            foreach (var m in mediaEl.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object) continue;

                string? url = null;
                if (m.TryGetProperty("url", out var u1) && u1.ValueKind == JsonValueKind.String) url = u1.GetString();
                else if (m.TryGetProperty("media_url", out var u2) && u2.ValueKind == JsonValueKind.String) url = u2.GetString();
                else if (m.TryGetProperty("file_url", out var u3) && u3.ValueKind == JsonValueKind.String) url = u3.GetString();

                if (!string.IsNullOrEmpty(url)) urls.Add(url);
            }
        }
        catch
        {
            // 解析失败就只显示文本
        }

        return urls.Distinct().ToList();
    }
}

/// <summary>动态正文里的内容块：`content` 是 JSON 字符串，包着 text / media。</summary>
public sealed class FeedContent
{
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("media")] public List<MediaItem>? Media { get; set; }
}

public sealed class MediaItem
{
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("media_url")] public string? MediaUrl { get; set; }
    [JsonPropertyName("file_url")] public string? FileUrl { get; set; }
}

public sealed class LikeEntry
{
    [JsonPropertyName("like_id")] public string? LikeId { get; set; }
    [JsonPropertyName("feed_id")] public string? FeedId { get; set; }
    [JsonPropertyName("user_id")] public string? UserId { get; set; }
    [JsonPropertyName("create_dt")] public long? CreateDt { get; set; }
}

public sealed class CommentEntry
{
    [JsonPropertyName("comment_id")] public string? CommentId { get; set; }
    [JsonPropertyName("feed_id")] public string? FeedId { get; set; }
    [JsonPropertyName("user_id")] public string? UserId { get; set; }
    [JsonPropertyName("content")] public string? Content { get; set; }
    /// <summary>被回复的人 userId（0/null 表示不是回复）</summary>
    [JsonPropertyName("reply_to")] public string? ReplyTo { get; set; }
    [JsonPropertyName("create_dt")] public long? CreateDt { get; set; }
}

/// <summary>
/// 融云圈接口统一响应外壳：`{"code":20000,"msg":"..","result":..}`。
/// 注意：成功码是 **20000**（主 API /api 的是 10000，两套不同，别混）。
/// </summary>
public sealed class MomentsEnvelope
{
    [JsonPropertyName("code")] public int? Code { get; set; }
    [JsonPropertyName("msg")] public string? Msg { get; set; }
    [JsonPropertyName("result")] public JsonElement? Result { get; set; }
}
