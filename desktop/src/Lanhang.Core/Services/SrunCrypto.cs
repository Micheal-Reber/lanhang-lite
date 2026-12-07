using System.Security.Cryptography;
using System.Text;

namespace Lanhang.Core.Services;

/// <summary>
/// 深澜（Srun）5.x 认证用到的加密原语。对应 engine 的 campusnet/SrunCrypto.kt。
///
/// 全部手写 + BCL 自带，不引第三方库：协议只要这四种，加起来不到 200 行。
///
/// **两个必须照抄的细节**（写错一个就 100% 登录失败，服务端只回一句密码错误）：
/// 1. 自定义 base64 字母表（不是标准表）；
/// 2. XXTEA 的混合公式是门户 JS 被混淆后的 `A + (B ^ C) + D` 三加号形式，
///    与标准 XXTEA 数学上**并不等价**。照标准实现能跑通本地自测，但服务端一律回
///    `auth_info_error`（Android 侧 2026-10-25 校内实测）。
/// </summary>
public static class SrunCrypto
{
    /// <summary>深澜自定义字母表，长度必须 64</summary>
    private const string Alphabet = "LVoJPiCN2R8G90yg+hmFHuacZ1OWMnrsSTXkYpUq/3dlbfKwv6xztjI7DeBE45QA";

    /// <summary>XXTEA 的 delta；0x9E3779B9 在 int 里是负数，溢出回绕正好等价 JS 的 `>>> 0`</summary>
    private const int Delta = unchecked((int)0x9E3779B9);

    public static string Md5Hex(string text) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static string Sha1Hex(string text) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>5.x 的 `hmd5`：HMAC-MD5(key = challenge, msg = 密码)</summary>
    public static string HmacMd5Hex(string key, string message)
    {
        using var hmac = new HMACMD5(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(message))).ToLowerInvariant();
    }

    /// <summary>
    /// `info` 参数：`{SRBX1}` + 自定义 base64(XXTEA(json, challenge))。
    /// [json] 必须是紧凑序列化、键序固定（见 CampusNetApi 的 BuildInfoJson）。
    /// </summary>
    public static string SrunInfo(string json, string challenge) =>
        "{SRBX1}" + CustomBase64(EncryptXxtea(json, challenge));

    /// <summary>
    /// 深澜变体 XXTEA。输出长度固定为 `v.Length * 4` 字节（含末尾追加的长度字），**不裁剪**。
    /// </summary>
    private static byte[] EncryptXxtea(string data, string key)
    {
        if (data.Length == 0) return [];

        var v = WordsOf(data, includeLength: true);
        var k = WordsOf(key, includeLength: false);
        if (k.Length < 4)
        {
            Array.Resize(ref k, 4); // JS 越界取 undefined，位运算当 0
        }

        // JS: var n = v.length - 1 —— n 是「最后一个下标」，不是元素个数
        var n = v.Length - 1;
        var z = v[n];
        var d = 0;
        var rounds = 6 + 52 / (n + 1);

        unchecked
        {
            while (rounds-- > 0)
            {
                d += Delta;
                var e = (int)((uint)d >> 2) & 3;

                for (var p = 0; p < n; p++)
                {
                    var y = v[p + 1];
                    var m = ((int)((uint)z >> 5)) ^ (y << 2);
                    m += (((int)((uint)y >> 3)) ^ (z << 4) ^ (d ^ y));
                    m += k[(p & 3) ^ e] ^ z;
                    z = v[p] + m;
                    v[p] = z;
                }

                var yLast = v[0];
                var mLast = ((int)((uint)z >> 5)) ^ (yLast << 2);
                mLast += (((int)((uint)yLast >> 3)) ^ (z << 4) ^ (d ^ yLast));
                mLast += k[(n & 3) ^ e] ^ z;
                z = v[n] + mLast;
                v[n] = z;
            }
        }

        var output = new byte[v.Length * 4];
        for (var i = 0; i < output.Length; i++)
        {
            output[i] = (byte)((uint)v[i >> 2] >> ((i & 3) << 3));
        }

        return output;
    }

    /// <summary>
    /// 每 4 个 UTF-16 码元压进一个 32 位字（小端），可选追加码元数作为长度字。
    /// 与 JS 的 `s(str, includeLength)` 一致：取完整码元（不是低字节）。
    /// </summary>
    private static int[] WordsOf(string text, bool includeLength)
    {
        var length = text.Length;
        var wordCount = (length & 3) == 0 ? length >> 2 : (length >> 2) + 1;
        var result = new int[includeLength ? wordCount + 1 : wordCount];

        if (includeLength)
        {
            result[wordCount] = length;
        }

        unchecked
        {
            for (var i = 0; i < length; i++)
            {
                result[i >> 2] |= text[i] << ((i & 3) << 3);
            }
        }

        return result;
    }

    /// <summary>标准 base64 流程，但字母表换成深澜那张表</summary>
    private static string CustomBase64(byte[] bytes)
    {
        var builder = new StringBuilder((bytes.Length + 2) / 3 * 4);

        for (var i = 0; i < bytes.Length; i += 3)
        {
            var b0 = bytes[i];
            var b1 = i + 1 < bytes.Length ? bytes[i + 1] : (byte)0;
            var b2 = i + 2 < bytes.Length ? bytes[i + 2] : (byte)0;
            var rest = bytes.Length - i;

            builder.Append(Alphabet[b0 >> 2]);
            builder.Append(Alphabet[((b0 & 0x03) << 4) | (b1 >> 4)]);
            builder.Append(rest > 1 ? Alphabet[((b1 & 0x0f) << 2) | (b2 >> 6)] : '=');
            builder.Append(rest > 2 ? Alphabet[b2 & 0x3f] : '=');
        }

        return builder.ToString();
    }
}
