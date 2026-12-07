namespace Lanhang.Core.Domain;

/// <summary>
/// 作息时间表：节次 → 上课 / 下课钟点。对应 app/schedule/PeriodClock.kt。
///
/// 课表接口只给节次号，不给钟点，全校按这里统一换算。
/// 网格、提醒、导出、悬浮窗**全部**走这一份，不要在别处再硬编码时间表
/// （Android 侧历史上出现过 3 份副本，改一处漏两处）。
/// </summary>
public static class PeriodClock
{
    /// <summary>12 节：08:00-08:45 … 21:45-22:30（第 4 节后午休、第 8 节后晚饭）</summary>
    private static readonly (TimeOnly Start, TimeOnly End)[] Ranges =
    [
        (new TimeOnly(8, 0), new TimeOnly(8, 45)),
        (new TimeOnly(8, 55), new TimeOnly(9, 40)),
        (new TimeOnly(10, 0), new TimeOnly(10, 45)),
        (new TimeOnly(10, 55), new TimeOnly(11, 40)),
        (new TimeOnly(14, 0), new TimeOnly(14, 45)),
        (new TimeOnly(14, 55), new TimeOnly(15, 40)),
        (new TimeOnly(16, 0), new TimeOnly(16, 45)),
        (new TimeOnly(16, 55), new TimeOnly(17, 40)),
        (new TimeOnly(19, 0), new TimeOnly(19, 45)),
        (new TimeOnly(19, 55), new TimeOnly(20, 40)),
        (new TimeOnly(20, 50), new TimeOnly(21, 35)),
        (new TimeOnly(21, 45), new TimeOnly(22, 30)),
    ];

    public static int Count => Ranges.Length;

    /// <summary>
    /// 第 4、8 节之后是午休 / 晚休：跨过它们的连堂课不能合并成一整块
    /// （上午第 4 节和下午第 5 节之间隔着休息带，合并会把带子吞掉）。
    /// </summary>
    public static IReadOnlySet<int> BreakAfterPeriods { get; } = new HashSet<int> { 4, 8 };

    public static TimeOnly? Start(int period) =>
        period >= 1 && period <= Ranges.Length ? Ranges[period - 1].Start : null;

    public static TimeOnly? End(int period) =>
        period >= 1 && period <= Ranges.Length ? Ranges[period - 1].End : null;

    /// <summary>当天分钟数（0-1439）；越界返回 -1</summary>
    public static int StartMinute(int period) => ToMinutes(Start(period));

    public static int EndMinute(int period) => ToMinutes(End(period));

    public static int ToMinutes(TimeOnly? time) =>
        time is null ? -1 : time.Value.Hour * 60 + time.Value.Minute;

    /// <summary>「08:00-11:40」；越界返回空串</summary>
    public static string RangeText(int startPeriod, int endPeriod)
    {
        var start = Start(startPeriod);
        if (start is null) return "";
        var end = End(endPeriod >= startPeriod ? endPeriod : startPeriod);
        if (end is null) return "";
        return $"{Format(start.Value)}-{Format(end.Value)}";
    }

    public static string? StartText(int period) => Start(period)?.ToString("HH:mm");

    public static string? EndText(int period) => End(period)?.ToString("HH:mm");

    private static string Format(TimeOnly time) => time.ToString("HH:mm");
}
