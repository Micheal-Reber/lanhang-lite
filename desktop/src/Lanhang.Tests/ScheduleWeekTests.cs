using Lanhang.Core.Domain;
using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// 「今天是第几周」的推算。
///
/// 这是全应用最容易错的一处：服务端下发的「当前周次」是拉取那一刻的值，
/// 缓存放一周就会错位，所以用（锚点时间 → 锚点周次）按自然周推进。
/// </summary>
public sealed class ScheduleWeekTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lh-week-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Session _session;
    private readonly ScheduleWeek _week;

    public ScheduleWeekTests()
    {
        _session = new Session(new AppStore(_dir));
        _week = new ScheduleWeek(_session, () => 0);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static readonly DateTime AnchorMonday = new(2026, 9, 7);

    private void SetAnchor(int week)
    {
        _session.ScheduleWeekAnchorAt = new DateTimeOffset(AnchorMonday).ToUnixTimeMilliseconds();
        _session.ScheduleWeekAnchorWeek = week;
    }

    [Fact]
    public void 锚点后第11周是第12周()
    {
        SetAnchor(1);

        Assert.Equal(12, _week.Current(1, 1, 20, AnchorMonday.AddDays(7 * 11)));
    }

    [Fact]
    public void 超出学期区间钳制到末周()
    {
        SetAnchor(1);

        Assert.Equal(20, _week.Current(1, 1, 20, AnchorMonday.AddDays(7 * 30)));
    }

    [Fact]
    public void 假期rawWeek返回null()
    {
        SetAnchor(1);

        // 提醒必须用它：钳制后的周次会让整个假期每天早八都响
        Assert.Null(_week.RawWeekOf(AnchorMonday.AddDays(7 * 30), 1, 1, 20));
    }

    [Fact]
    public void 开学前rawWeek返回null()
    {
        SetAnchor(1);

        Assert.Null(_week.RawWeekOf(AnchorMonday.AddDays(-7), 1, 1, 20));
    }

    [Fact]
    public void DateOf按锚点反推日期()
    {
        SetAnchor(1);

        Assert.Equal(AnchorMonday.AddDays(7 * 11), _week.DateOf(12, 0, 1));
    }

    [Fact]
    public void DateOf带上星期偏移()
    {
        SetAnchor(1);

        Assert.Equal(AnchorMonday.AddDays(7 * 11 + 3), _week.DateOf(12, 3, 1));
    }

    [Fact]
    public void 没有锚点也没有缓存时DateOf返回null()
    {
        Assert.Null(_week.DateOf(12, 0, 1));
    }

    [Fact]
    public void MondayOf把周日归到本周一()
    {
        var sunday = new DateTime(2026, 9, 13);

        Assert.Equal(new DateTime(2026, 9, 7), ScheduleWeek.MondayOf(sunday));
    }

    [Fact]
    public void 周一之间相差一周()
    {
        Assert.Equal(3, ScheduleWeek.WeeksBetween(AnchorMonday, AnchorMonday.AddDays(21)));
    }
}
