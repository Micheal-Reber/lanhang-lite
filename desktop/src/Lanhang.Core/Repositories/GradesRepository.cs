using System.Text.Json;
using Lanhang.Core.Models;
using Lanhang.Core.Services;

namespace Lanhang.Core.Repositories;

/// <summary>
/// 成绩仓储。与课表同一个 miniapp 会话，不需要二次握手（已实测）。
/// </summary>
public sealed class GradesRepository
{
    private readonly MiniappApi _miniapp;

    public GradesRepository(MiniappApi miniapp)
    {
        _miniapp = miniapp;
    }

    public async Task<List<TermInfo>> GetTermsAsync(CancellationToken ct = default)
    {
        var raw = await _miniapp.GetXnxqListRawAsync(ct).ConfigureAwait(false);
        return ParseList<TermInfo>(raw, "学期列表");
    }

    public async Task<List<GradeItem>> GetScoresAsync(string termId, CancellationToken ct = default)
    {
        var raw = await _miniapp.GetStudentScoreRawAsync(termId, ct).ConfigureAwait(false);
        return ParseList<GradeItem>(raw, "成绩");
    }

    private static List<T> ParseList<T>(string raw, string what)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new ApiException(-1, $"{what}响应不是 JSON 对象");
            }

            var hasCode = root.TryGetProperty("code", out var code);
            var codeValue = hasCode && code.ValueKind == JsonValueKind.Number ? code.GetInt32() : -1;

            if (!hasCode || codeValue != 0)
            {
                var msg = root.TryGetProperty("msg", out var m) ? m.GetString() : null;
                throw new ApiException(codeValue,
                    string.IsNullOrWhiteSpace(msg) ? $"{what}请求失败" : msg!);
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                // 期中没有成绩时服务端会给空数组，不是错误
                return [];
            }

            return data.Deserialize<List<T>>(RceJson.Options) ?? [];
        }
        catch (JsonException)
        {
            throw new ApiException(-1, $"{what}数据不是合法 JSON");
        }
    }
}
