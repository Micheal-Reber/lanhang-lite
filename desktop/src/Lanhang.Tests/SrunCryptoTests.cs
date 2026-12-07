using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// 深澜认证的加密原语与门户解析。
///
/// 这些值写错的表现都是「密码错误」，从界面完全看不出来，
/// 所以每种原语都用公开测试向量钉死；XXTEA 是深澜变体，没有公开向量，
/// 只能固定「长度关系 + 确定性」这两条可验证性质。
/// </summary>
public sealed class SrunCryptoTests
{
    [Fact]
    public void MD5公开向量()
    {
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", SrunCrypto.Md5Hex("abc"));
    }

    [Fact]
    public void SHA1公开向量()
    {
        Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", SrunCrypto.Sha1Hex("abc"));
    }

    [Fact]
    public void HMAC_MD5公开向量()
    {
        // RFC 2104 标准向量：key="key", msg="The quick brown fox jumps over the lazy dog"
        Assert.Equal("80070713463e7749b90c2dc24911e275",
            SrunCrypto.HmacMd5Hex("key", "The quick brown fox jumps over the lazy dog"));
    }

    [Fact]
    public void info带SRBX1前缀()
    {
        var info = SrunCrypto.SrunInfo("""{"a":"b"}""", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

        Assert.StartsWith("{SRBX1}", info);
    }

    [Fact]
    public void info编码只用深澜字母表()
    {
        const string alphabet = "LVoJPiCN2R8G90yg+hmFHuacZ1OWMnrsSTXkYpUq/3dlbfKwv6xztjI7DeBE45QA";
        var info = SrunCrypto.SrunInfo("""{"username":"2023","password":"x"}""",
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

        foreach (var ch in info["{SRBX1}".Length..])
        {
            Assert.True(ch == '=' || alphabet.Contains(ch), $"非法字符 {ch}");
        }
    }

    [Fact]
    public void info长度符合XXTEA规则()
    {
        // 明文长度 L（UTF-16 码元）→ 字数 = ceil(L/4)+1（含长度字）→ 字节 = 字数*4 → base64 每 3 字节 4 字符
        const string json = """{"username":"a","password":"b"}""";
        var info = SrunCrypto.SrunInfo(json, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

        var wordCount = (json.Length & 3) == 0 ? json.Length / 4 : json.Length / 4 + 1;
        var expectedBytes = (wordCount + 1) * 4;

        Assert.Equal(((expectedBytes + 2) / 3) * 4, info["{SRBX1}".Length..].Length);
    }

    [Fact]
    public void info对同一输入是确定的()
    {
        const string challenge = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var a = SrunCrypto.SrunInfo("""{"x":"y"}""", challenge);
        var b = SrunCrypto.SrunInfo("""{"x":"y"}""", challenge);

        Assert.Equal(a, b);
    }

    [Fact]
    public void info随challenge变化()
    {
        var a = SrunCrypto.SrunInfo("""{"x":"y"}""", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
        var b = SrunCrypto.SrunInfo("""{"x":"y"}""", "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210");

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void info明文字段顺序固定()
    {
        // 键序影响密文，服务端按固定顺序解，不能随手改
        var json = CampusNetApi.BuildInfoJson("2023@stu.nchu.edu.cn", "pwd", "10.1.2.3", "1");

        Assert.Equal(
            """{"username":"2023@stu.nchu.edu.cn","password":"pwd","ip":"10.1.2.3","acid":"1","enc_ver":"srun_bx1"}""",
            json);
    }

    [Fact]
    public void info会转义引号()
    {
        var json = CampusNetApi.BuildInfoJson("""a"b""", """c\d""", "1.1.1.1", "1");

        Assert.Contains("""a\"b""", json);
        Assert.Contains("""c\\d""", json);
    }
}

/// <summary>门户登录页的身份域下拉解析。</summary>
public sealed class SrunDomainTests
{
    private const string SampleHtml = """
        <html><body>
        <select id="domain" name="domain">
          <option value="0-@nchu.edu.cn">教职工</option>
          <option value="1-@stu.nchu.edu.cn" selected>学生用户</option>
          <option value="2-@tmp">其他用户</option>
          <option value="3-guestaccess">访客</option>
          <option value="4-@tmp">科院学生</option>
        </select>
        </body></html>
        """;

    [Fact]
    public void 带selected的排最前且去重()
    {
        var domains = CampusNetApi.ParseDomains(SampleHtml);

        Assert.Equal(["@stu.nchu.edu.cn", "@nchu.edu.cn", "@tmp"], domains);
    }

    [Fact]
    public void 没有at的不是身份域()
    {
        Assert.DoesNotContain(CampusNetApi.ParseDomains(SampleHtml), d => d == "guestaccess");
    }

    [Fact]
    public void 读不到下拉返回空表()
    {
        Assert.Empty(CampusNetApi.ParseDomains("<html><body>门户改版了</body></html>"));
    }
}
