using Lanhang.Core.Models;
namespace Lanhang.Core.Domain;

/// <summary>合并后的一节课：[Start]~[End] 是节次区间，连堂会合成一条</summary>
public sealed record Block(string Name, string Room, int Start, int End, string Teacher = "");

/// <summary>
/// 「某天有哪些课」的唯一实现。对应 app/schedule/DayCourses.kt。
///
/// 周次过滤、单双周、连堂合并、跨午休不合并全在这里。
/// 课表网格、提醒、导出、悬浮窗都调它，不要各写一份。
/// </summary>
public static class DayCourses
{
    private static readonly string[] DayNames =
        ["星期一", "星期二", "星期三", "星期四", "星期五", "星期六", "星期日"];

    /// <param name="dayIndex">0 = 周一 … 6 = 周日</param>
    /// <param name="week">教学周（用于过滤周次与单双周）</param>
    /// <param name="localCourses">自建课程（可选，与学校课表分开存）</param>
    public static List<Block> Of(ScheduleData data, int dayIndex, int week,
        IEnumerable<Block>? localCourses = null)
    {
        if (dayIndex < 0 || dayIndex >= DayNames.Length) return [];

        var targetName = DayNames[dayIndex];
        var day = data.Schedule?.FirstOrDefault(d => d.DayName?.Trim() == targetName);
        var items = new List<Block>();

        foreach (var period in day?.Periods ?? [])
        {
            if (!int.TryParse(period.PeriodName?.Trim(), out var number)) continue;
            if (number < 1 || number > PeriodClock.Count) continue;

            foreach (var course in period.Courses ?? [])
            {
                if (!course.IsWeekValid(week) || !course.IsOddEvenValid(week)) continue;

                items.Add(new Block(
                    Name: string.IsNullOrWhiteSpace(course.Name) ? "未命名课程" : course.Name.Trim(),
                    Room: course.Room?.Trim() ?? "",
                    Start: number,
                    End: number,
                    Teacher: course.Teacher?.Trim() ?? ""));
            }
        }

        // 自建层：与网格同一套口径（1..12 夹取、按周过滤）
        foreach (var local in localCourses ?? [])
        {
            var start = Math.Clamp(local.Start, 1, PeriodClock.Count);
            var end = Math.Clamp(local.End, start, PeriodClock.Count);
            items.Add(local with { Start = start, End = end });
        }

        return Merge(items.OrderBy(b => b.Start).ToList());
    }

    /// <summary>
    /// 合并同一门课的多条记录：
    /// 服务端可能把连堂课拆成「节次重叠」的多条（同一节重复下发、或 5-6 与 6-7 相交），
    /// 只认严格首尾相接会让渲染出来的块互相压住，所以按「相交或相邻即合并」取并集，
    /// 但不允许跨过午休 / 晚休。
    /// </summary>
    public static List<Block> Merge(List<Block> items)
    {
        if (items.Count == 0) return items;

        var result = new List<Block>();
        foreach (var item in items.OrderBy(b => b.Start))
        {
            if (result.Count == 0)
            {
                result.Add(item);
                continue;
            }

            var last = result[^1];
            var sameCourse = last.Name == item.Name && last.Room == item.Room;
            var mergedEnd = Math.Max(last.End, item.End);
            var connects = item.Start <= last.End + 1;
            var crossesBreak = PeriodClock.BreakAfterPeriods.Any(p => p >= last.Start && p < mergedEnd);

            if (sameCourse && connects && !crossesBreak)
            {
                result[^1] = last with
                {
                    End = mergedEnd,
                    // 连堂合并时保留非空教师（服务端有的节次缺教师字段）
                    Teacher = string.IsNullOrWhiteSpace(last.Teacher) ? item.Teacher : last.Teacher,
                };
            }
            else
            {
                result.Add(item);
            }
        }

        return result;
    }

    public static string DayName(int dayIndex) =>
        dayIndex >= 0 && dayIndex < DayNames.Length ? DayNames[dayIndex] : "";
}
