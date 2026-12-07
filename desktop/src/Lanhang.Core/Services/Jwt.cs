using System.Text;
using System.Text.RegularExpressions;

namespace Lanhang.Core.Services;

/// <summary>
/// JWT 是否还在有效期内（留 5 分钟余量）。对应 engine 的 net/Jwt.kt。
///
/// 为什么必须判：网关校验 `Token` 头时对过期令牌直接回 `Error.aspx?code=4000`，
/// 界面上只表现为「身份信息已过期」，完全看不出是本地令牌过期。
/// 解析失败一律当过期 —— 宁可多刷一次，也别拿废令牌去撞。
/// </summary>
public static class Jwt
{
    public static bool IsFresh(string token)
    {
        try
        {
            if (string.IsNullOrEmpty(token)) return false;

            var parts = token.Split('.');
            if (parts.Length < 3) return false;

            var payload = Base64UrlDecode(parts[1]);
            var json = Encoding.UTF8.GetString(payload);

            var match = Regex.Match(json, "\"exp\"\\s*:\\s*(\\d+)");
            if (!match.Success) return false;

            if (!long.TryParse(match.Groups[1].Value, out var exp)) return false;

            var expiresAtMs = exp * 1000L;
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return expiresAtMs - nowMs > 5 * 60 * 1000L;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] Base64UrlDecode(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }
}
