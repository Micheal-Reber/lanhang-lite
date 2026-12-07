using Lanhang.Core.Domain;
using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// 工作圈过滤规则。这是唯一会「自作主张隐藏用户内容」的地方，
/// 判定顺序错了就会吞掉正常动态，所以每条规则都钉死。
/// </summary>
public sealed class MomentFilterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lh-filter-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly MomentFilterService _filter;

    private const string Self = "self-user";

    public MomentFilterTests()
    {
        _filter = new MomentFilterService(new AppStore(_dir));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ---------------- 文本归一化 ----------------

    [Fact]
    public void 全角转半角()
    {
        Assert.Equal("vx: 123", MomentTextRules.Normalize("ＶＸ：　１２３"));
    }

    [Fact]
    public void 连续空白折叠成一个空格()
    {
        Assert.Equal("a b", MomentTextRules.Normalize("a    \n\t b"));
    }

    [Fact]
    public void 大小写不敏感()
    {
        Assert.Equal("abc", MomentTextRules.Normalize("AbC"));
    }

    // ---------------- 失物招领豁免 ----------------

    [Theory]
    [InlineData("有没有人捡到一部手机", true)]
    [InlineData("丢了耳机，谁看到联系我", true)]
    [InlineData("失物招领：一卡通", true)]
    [InlineData("原价出耳机，包邮", false)]
    public void 失物招领词被豁免(string text, bool expected)
    {
        Assert.Equal(expected, MomentTextRules.IsProtected(text));
    }

    // ---------------- 判定顺序 ----------------

    [Fact]
    public void 广告词命中就隐藏()
    {
        Assert.True(_filter.ShouldHide("other", "原价出一台吉他，包邮", Self));
    }

    [Fact]
    public void 失物招领不被广告词误杀()
    {
        // 「联系我」+ 手机号是广告特征，但它是在找东西 —— 必须放行
        Assert.False(_filter.ShouldHide("other", "捡到一张卡，失主联系我 138xxxx", Self));
    }

    [Fact]
    public void 自己发的永远显示()
    {
        Assert.False(_filter.ShouldHide(Self, "原价出吉他，包邮", Self));
    }

    [Fact]
    public void 屏蔽用户优先于失物豁免()
    {
        _filter.Block(new BlockedPerson { UserId = "annoying", Name = "某人" });

        // 内容本身是失物招领（通常豁免），但用户明确屏蔽了他 —— 仍然隐藏
        Assert.True(_filter.ShouldHide("annoying", "捡到一把伞，失主联系我", Self));
    }

    [Fact]
    public void 屏蔽用户可以解除()
    {
        _filter.Block(new BlockedPerson { UserId = "annoying", Name = "某人" });
        Assert.True(_filter.IsBlocked("annoying"));

        _filter.Unblock("annoying");
        Assert.False(_filter.IsBlocked("annoying"));
    }

    [Fact]
    public void 关掉广告档后同样的内容就出现()
    {
        const string text = "原价出吉他，包邮";

        Assert.True(_filter.ShouldHide("other", text, Self));

        _filter.AdEnabled = false;
        Assert.False(_filter.ShouldHide("other", text, Self));
    }

    [Fact]
    public void 自定义关键词支持多词单条规则()
    {
        _filter.AddKeyword("演唱会 门票");

        Assert.True(_filter.ShouldHide("other", "演唱会门票转让", Self));
        Assert.False(_filter.ShouldHide("other", "演唱会很好看", Self));
    }

    [Fact]
    public void 重复添加同一个关键词只留一条()
    {
        _filter.AddKeyword("考研");
        _filter.AddKeyword("考研");

        Assert.Single(_filter.Keywords);
    }

    [Fact]
    public void 过滤设置能持久化()
    {
        _filter.AddKeyword("考研资料");
        _filter.Block(new BlockedPerson { UserId = "u1", Name = "某人" });
        _filter.AdEnabled = false;

        var reloaded = new MomentFilterService(new AppStore(_dir));

        Assert.Contains("考研资料", reloaded.Keywords);
        Assert.True(reloaded.IsBlocked("u1"));
        Assert.False(reloaded.AdEnabled);
    }
}
