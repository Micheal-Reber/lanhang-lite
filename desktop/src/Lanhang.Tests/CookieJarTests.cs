using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// Cookie 匹配规则。这里的每一条都对应一个真机踩过的坑，改动前先看注释。
/// </summary>
public sealed class CookieJarTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lh-cookie-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private const string ApiUrl = "https://nginx-1.app.nchu.edu.cn/api/configuration/all";
    private const string RootUrl = "https://nginx-1.app.nchu.edu.cn/";

    [Fact]
    public void PathApiCookie只匹配Api路径()
    {
        var jar = new CookieJar(_dir);
        jar.StoreFromResponse(new Uri(ApiUrl), ["RCESESSIONID=abc; Path=/api; HttpOnly"]);

        Assert.Contains("RCESESSIONID=abc", jar.HeaderFor(new Uri(ApiUrl)));
        Assert.Null(jar.HeaderFor(new Uri(RootUrl)));
    }

    [Fact]
    public void FirstSessionCookieValue必须用Api斜杠探测()
    {
        // 登录下发的 RCESESSIONID 带 path=/api，用根路径探测会漏掉
        var jar = new CookieJar(_dir);
        jar.StoreFromResponse(new Uri(ApiUrl), ["RCESESSIONID=abc; Path=/api"]);

        Assert.Equal("abc", jar.FirstSessionCookieValue("https://nginx-1.app.nchu.edu.cn"));
    }

    [Fact]
    public void Cookie重启后仍然存在()
    {
        var jar = new CookieJar(_dir);
        jar.StoreFromResponse(new Uri(ApiUrl), ["RCESESSIONID=abc; Path=/api"]);

        var reloaded = new CookieJar(_dir);
        Assert.Equal("abc", reloaded.FirstSessionCookieValue("https://nginx-1.app.nchu.edu.cn"));
    }

    [Fact]
    public void 清除miniapp域不影响统一身份会话()
    {
        var jar = new CookieJar(_dir);
        jar.StoreFromResponse(new Uri(ApiUrl), ["RCESESSIONID=abc; Path=/api"]);
        jar.StoreFromResponse(new Uri("http://miniapp.app.nchu.edu.cn/api/common"),
            ["_uuid=xyz; Path=/"]);

        jar.ClearMatching("miniapp");

        Assert.Equal("abc", jar.FirstSessionCookieValue("https://nginx-1.app.nchu.edu.cn"));
        Assert.Null(jar.HeaderFor(new Uri("http://miniapp.app.nchu.edu.cn/api/common")));
    }

    [Fact]
    public void 过期Cookie会被丢弃()
    {
        var jar = new CookieJar(_dir);
        // Max-Age=0 表示删除
        jar.StoreFromResponse(new Uri(ApiUrl), ["RCESESSIONID=abc; Path=/api; Max-Age=0"]);

        Assert.Null(jar.FirstSessionCookieValue("https://nginx-1.app.nchu.edu.cn"));
    }

    [Fact]
    public void SecureCookie不随http发送()
    {
        var jar = new CookieJar(_dir);
        jar.StoreFromResponse(new Uri(ApiUrl), ["token=t; Path=/; Secure"]);

        Assert.Contains("token=t", jar.HeaderFor(new Uri("https://nginx-1.app.nchu.edu.cn/")));
        Assert.Null(jar.HeaderFor(new Uri("http://nginx-1.app.nchu.edu.cn/")));
    }

    [Fact]
    public void 子域Cookie按域后缀匹配()
    {
        var jar = new CookieJar(_dir);
        jar.StoreFromResponse(new Uri(ApiUrl), ["sid=1; Domain=.nchu.edu.cn; Path=/"]);

        Assert.Contains("sid=1", jar.HeaderFor(new Uri("https://miniapp.app.nchu.edu.cn/api/common")));
        Assert.Null(jar.HeaderFor(new Uri("https://example.com/")));
    }

    [Fact]
    public void HasMiniappSession仅认miniapp域()
    {
        var jar = new CookieJar(_dir);
        jar.StoreFromResponse(new Uri(ApiUrl), ["RCESESSIONID=abc; Path=/api"]);
        Assert.False(jar.HasMiniappSession());

        jar.StoreFromResponse(new Uri("http://miniapp.app.nchu.edu.cn/api/common"),
            ["_uuid=xyz; Path=/"]);
        Assert.True(jar.HasMiniappSession());
    }
}
