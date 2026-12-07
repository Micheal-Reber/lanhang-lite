using Lanhang.Core.Services;
using Lanhang.Core.Models;
namespace Lanhang.Core.Domain;

/// <summary>
/// 「实际当前周」的唯一推算口径。对应 app/schedule/ScheduleWeek.kt。
///
/// 为什么不能直接用服务端的 `当前周次`：那是**拉取那一刻**的周次，随缓存落盘后就不再变化。
/// 缓存放上一周，读出来还是上一周的周次，表现就是「过了第 8 周不自动进第 9 周」。
///
/// 正确做法是以（锚点时间 → 锚点周次）为基准，按自然周推进到今天。
/// 锚点在每次「不带 week 参数拉课表」成功时写入。
/// </summary>
public sealed class ScheduleWeek
{
    private readonly Session _session;
    private readonly Func<long> _cacheLastModified;

    public ScheduleWeek(Session session, Func<long> cacheLastModified)
    {
        _session = session;
        _cacheLastModified = cacheLastModified;
    }

    /// <summary>钳制到学期区间的可显示周次（课表页总要有周可显示）</summary>
    public int Current(int cachedWeek, int startWeek, int endWeek, DateTime? now = null)
    {
        var todayMonday = MondayOf(now ?? DateTime.Now);
        var raw = RawWeek(cachedWeek, todayMonday);
        var from = Math.Min(startWeek, endWeek);
        var to = Math.Max(startWeek, endWeek);
        return Math.Clamp(raw, from, to);
    }

    /// <summary>
    /// **不钳制**的真实周次：null = 这一天不在学期内（假期 / 开学前）。
    ///
    /// 提醒必须用它：`Current` 末尾的钳制是为「课表页总有周可显示」服务的，
    /// 假期里它会稳定返回末周，拿它排提醒就是整个暑假每天早八都响。
    /// </summary>
    public int? RawWeekOf(DateTime date, int cachedWeek, int startWeek, int endWeek)
    {
        var targetMonday = MondayOf(date);
        var raw = RawWeek(cachedWeek, targetMonday);
        var from = Math.Min(startWeek, endWeek);
        var to = Math.Max(startWeek, endWeek);
        return raw >= from && raw <= to ? raw : null;
    }

    /// <summary>第 week 周第 dayIndex 天（0=周一）的日期；没有锚点也没有缓存时返回 null</summary>
    public DateTime? DateOf(int week, int dayIndex, int cachedWeek)
    {
        var anchorAt = _session.ScheduleWeekAnchorAt;
        var anchorWeek = _session.ScheduleWeekAnchorWeek;

        DateTime monday;
        if (anchorAt > 0 && anchorWeek > 0)
        {
            monday = MondayOf(DateTimeOffset.FromUnixTimeMilliseconds(anchorAt).LocalDateTime)
                .AddDays(7 * (week - anchorWeek));
        }
        else
        {
            var modified = _cacheLastModified();
            if (modified <= 0 || cachedWeek <= 0) return null;
            monday = MondayOf(DateTimeOffset.FromUnixTimeMilliseconds(modified).LocalDateTime)
                .AddDays(7 * (week - cachedWeek));
        }

        return monday.AddDays(dayIndex);
    }

    private int RawWeek(int cachedWeek, DateTime todayMonday)
    {
        var anchorAt = _session.ScheduleWeekAnchorAt;
        var anchorWeek = _session.ScheduleWeekAnchorWeek;

        if (anchorAt > 0 && anchorWeek > 0)
        {
            var anchorMonday = MondayOf(DateTimeOffset.FromUnixTimeMilliseconds(anchorAt).LocalDateTime);
            return anchorWeek + WeeksBetween(anchorMonday, todayMonday);
        }

        var modified = _cacheLastModified();
        if (modified > 0)
        {
            var cacheMonday = MondayOf(DateTimeOffset.FromUnixTimeMilliseconds(modified).LocalDateTime);
            return cachedWeek + WeeksBetween(cacheMonday, todayMonday);
        }

        return cachedWeek;
    }

    public static int WeeksBetween(DateTime fromMonday, DateTime toMonday) =>
        (int)Math.Round((toMonday.Date - fromMonday.Date).TotalDays / 7.0);

    public static DateTime MondayOf(DateTime date)
    {
        var offset = ((int)date.DayOfWeek + 6) % 7; // 周一=0 … 周日=6
        return date.Date.AddDays(-offset);
    }

    /// <summary>距离下一个周一 00:00:05 的毫秒数（跨周自动跳转用）</summary>
    public static long MillisUntilNextWeek(DateTime? now = null)
    {
        var current = now ?? DateTime.Now;
        var nextMonday = MondayOf(current).AddDays(7).AddSeconds(5);
        var millis = (long)(nextMonday - current).TotalMilliseconds;
        return Math.Max(millis, 1000L);
    }
}
