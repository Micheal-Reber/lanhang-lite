using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Lanhang.Core.Models;

namespace Lanhang.Core.Services;

/// <summary>
/// 图片上传（工作圈发图）。协议来自官方融云实现：
///
/// 1. `GET /api/user/get_image_token` → `{token, key, server, domain}`；
/// 2. `POST {features.media.upload_urls[0]}` multipart（token / key / file）；
/// 3. 返回 `{"rc_url":{"path":"...","type":1}}`；`type == 1` 表示 path 已是完整 URL，
///    否则要拼上 `download_urls[0]`。
///
/// 🔴 `max_file_size` 的单位是 **MB**（本校 500）。当成字节算的话，上限只有 500 字节，
/// 任何照片都发不出去 —— Android 侧踩过这个坑。
/// </summary>
public sealed class MediaUploadService
{
    private const long FallbackMaxBytes = 10L * 1024 * 1024;
    private const long BytesPerMb = 1024L * 1024L;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(60),
    };

    private readonly RceApi _rce;
    private MediaServerInfo? _mediaConfig;

    public MediaUploadService(RceApi rce)
    {
        _rce = rce;
    }

    /// <summary>服务端允许的最大字节数（MB 换算，并限制在 10MB 以内）</summary>
    public async Task<long> MaxBytesAsync(CancellationToken ct = default)
    {
        var config = await EnsureConfigAsync(ct).ConfigureAwait(false);
        var serverBytes = config.MaxFileSize is > 0
            ? config.MaxFileSize.Value * BytesPerMb
            : (long?)null;

        return serverBytes is > 0 ? Math.Min(serverBytes.Value, FallbackMaxBytes) : FallbackMaxBytes;
    }

    private async Task<MediaServerInfo> EnsureConfigAsync(CancellationToken ct)
    {
        if (_mediaConfig is not null) return _mediaConfig;

        var config = await _rce.ConfigurationAllAsync(ct).ConfigureAwait(false);
        _mediaConfig = config?.Features?.Media ?? new MediaServerInfo();
        return _mediaConfig;
    }

    /// <summary>上传一张已压缩好的图片，返回可直接用于动态正文的 URL</summary>
    public async Task<string> UploadAsync(Stream content, string fileName, CancellationToken ct = default)
    {
        var config = await EnsureConfigAsync(ct).ConfigureAwait(false);
        var token = await _rce.GetImageUploadTokenAsync(ct).ConfigureAwait(false);

        var uploadUrl = config.UploadUrls?.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));
        if (string.IsNullOrWhiteSpace(uploadUrl) && !string.IsNullOrWhiteSpace(token?.Server))
        {
            uploadUrl = "http://" + token!.Server;
        }

        var downloadBase = config.DownloadUrls?.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));
        if (string.IsNullOrWhiteSpace(downloadBase) && !string.IsNullOrWhiteSpace(token?.Domain))
        {
            downloadBase = "http://" + token!.Domain;
        }

        if (string.IsNullOrWhiteSpace(uploadUrl))
        {
            throw new ApiException(-3, "没有拿到图片上传地址（configuration.features.media 为空）");
        }

        if (string.IsNullOrWhiteSpace(token?.Token))
        {
            throw new ApiException(-3, "没有拿到图片上传令牌");
        }

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(token.Token), "token");
        form.Add(new StringContent(fileName), "key");

        var fileContent = new StreamContent(content);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(fileContent, "file", fileName);

        using var response = await Http.PostAsync(uploadUrl, form, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var brief = body.Length <= 160 ? body : body[..160];
            throw new ApiException((int)response.StatusCode, $"图片上传失败（HTTP {(int)response.StatusCode}）：{brief}", body);
        }

        return ResolveUrl(body, downloadBase, fileName);
    }

    /// <summary>从上传响应里取最终 URL</summary>
    internal static string ResolveUrl(string body, string? downloadBase, string fileName)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("rc_url", out var rcUrl) &&
                rcUrl.ValueKind == JsonValueKind.Object &&
                rcUrl.TryGetProperty("path", out var pathEl) &&
                pathEl.ValueKind == JsonValueKind.String)
            {
                var path = pathEl.GetString() ?? "";

                if (!string.IsNullOrWhiteSpace(path))
                {
                    var type = rcUrl.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.Number
                        ? typeEl.GetInt32()
                        : 0;

                    // type == 1：服务端已经给了完整地址
                    if (type == 1) return path;

                    if (!string.IsNullOrWhiteSpace(downloadBase))
                    {
                        return $"{downloadBase.TrimEnd('/')}/{path.TrimStart('/')}";
                    }
                }
            }
        }
        catch (JsonException)
        {
            // 响应不是 JSON 就走兜底拼接
        }

        if (string.IsNullOrWhiteSpace(downloadBase))
        {
            throw new ApiException(-3, "上传成功但没有可用的访问域名（download_urls 为空）", body);
        }

        return $"{downloadBase.TrimEnd('/')}/{fileName}";
    }
}
