using System.Text.Json.Serialization;

namespace Lanhang.Core.Models;

/// <summary>
/// 工作圈互动消息（`GET /moments/api/message/history` 的元素）：
/// 谁评论了我 / 谁赞了我。
///
/// 注意 `result` 是**裸数组**，不是 `{data:[...]}`。
/// </summary>
public sealed class InteractionMessage
{
    public const int TypeComment = 1;
    public const int TypeLike = 2;

    [JsonPropertyName("message_id")] public string? MessageId { get; set; }
    [JsonPropertyName("feed_id")] public string? FeedId { get; set; }
    [JsonPropertyName("user_id")] public string? UserId { get; set; }
    /// <summary>1 = 评论，2 = 赞</summary>
    [JsonPropertyName("type")] public int? Type { get; set; }
    [JsonPropertyName("status")] public int? Status { get; set; }
    [JsonPropertyName("comment_content")] public string? CommentContent { get; set; }
    [JsonPropertyName("reply_to")] public string? ReplyTo { get; set; }
    [JsonPropertyName("create_dt")] public long? CreateDt { get; set; }

    public bool IsComment => Type == TypeComment;
}

/// <summary>图片上传令牌：`GET /api/user/get_image_token`。</summary>
public sealed class MediaUploadToken
{
    [JsonPropertyName("token")] public string? Token { get; set; }
    [JsonPropertyName("key")] public string? Key { get; set; }
    /// <summary>上传服务器（形如 `host:port`，不带协议）</summary>
    [JsonPropertyName("server")] public string? Server { get; set; }
    /// <summary>下载域名（同上，不带协议）</summary>
    [JsonPropertyName("domain")] public string? Domain { get; set; }
    [JsonPropertyName("target")] public string? Target { get; set; }
}

/// <summary>媒体服务配置：`/api/configuration/all` 的 `features.media`。</summary>
public sealed class MediaServerInfo
{
    [JsonPropertyName("type")] public int? Type { get; set; }

    /// <summary>⚠️ 单位是 **MB**（不是字节）。本校实测 500。</summary>
    [JsonPropertyName("max_file_size")] public long? MaxFileSize { get; set; }

    [JsonPropertyName("upload_urls")] public List<string>? UploadUrls { get; set; }
    [JsonPropertyName("download_urls")] public List<string>? DownloadUrls { get; set; }
}

/// <summary>
/// 发布动态时 `content.media` 的元素。
/// 与读取时用的 <see cref="MediaItem"/> 字段不同：发布要 `type/url/thumbnail/digest`。
/// </summary>
public sealed class PublishedMedia
{
    [JsonPropertyName("type")] public int Type { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("thumbnail")] public string Thumbnail { get; set; } = "";
    [JsonPropertyName("digest")] public string Digest { get; set; } = "";
}
