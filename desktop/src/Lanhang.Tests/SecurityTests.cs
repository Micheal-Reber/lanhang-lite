using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// 登录密码的 RSA 加密。
///
/// 服务端只认 PKCS#1 v1.5（不是 OAEP），密钥 1024 位；
/// 这两个数值写错的表现都是「密码错误」，很难从界面看出来。
/// </summary>
public sealed class SecurityTests
{
    [Fact]
    public void 密文长度等于密钥字节数()
    {
        var cipher = Convert.FromBase64String(Security.EncryptPassword("test-password-123"));

        Assert.Equal(128, cipher.Length); // 1024 位 = 128 字节
    }

    [Fact]
    public void 同一明文两次加密结果不同()
    {
        // PKCS#1 v1.5 带随机填充：结果必须不同，否则说明填充没生效
        Assert.NotEqual(Security.EncryptPassword("same"), Security.EncryptPassword("same"));
    }

    [Fact]
    public void 空密码也能加密()
    {
        Assert.NotEmpty(Security.EncryptPassword(""));
    }
}

/// <summary>JWT 有效期判断：过期令牌拿去请求只会得到「身份鉴权失败」，看不出是过期。</summary>
public sealed class JwtTests
{
    private static string TokenWithExp(long exp)
    {
        var payload = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes($$"""{"exp":{{exp}}}"""))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        return $"header.{payload}.signature";
    }

    [Fact]
    public void 还有一小时算新鲜()
    {
        var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();

        Assert.True(Jwt.IsFresh(TokenWithExp(exp)));
    }

    [Fact]
    public void 只剩两分钟算过期()
    {
        // 留 5 分钟余量：快过期就提前刷新，别拿废令牌去撞
        var exp = DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds();

        Assert.False(Jwt.IsFresh(TokenWithExp(exp)));
    }

    [Fact]
    public void 格式不对按过期处理()
    {
        Assert.False(Jwt.IsFresh(""));
        Assert.False(Jwt.IsFresh("not-a-jwt"));
        Assert.False(Jwt.IsFresh("a.b.c"));
    }
}
