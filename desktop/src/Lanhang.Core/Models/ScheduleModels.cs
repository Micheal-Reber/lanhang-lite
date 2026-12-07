using System.Text.Json.Serialization;

namespace Lanhang.Core.Models;

/// <summary>
/// `GetSchedule` 的数据结构。对应 app/schedule/ScheduleModels.kt。
///
/// 字段名是**中文**，必须逐一用 JsonPropertyName 钉死 —— 这是服务端的原始 key，
/// 改了就拿不到数据，而且不会有任何报错（反序列化只是留空）。
/// </summary>
public sealed class ScheduleResponse
{
    [JsonPropertyName("code")] public int? Code { get; set; }
    [JsonPropertyName("msg")] public string? Msg { get; set; }
    [JsonPropertyName("data")] public ScheduleData? Data { get; set; }
}

public sealed class ScheduleData
{
    [JsonPropertyName("xnxqId")] public string? TermId { get; set; }
    [JsonPropertyName("week")] public WeekInfo? WeekInfo { get; set; }
    [JsonPropertyName("schedule")] public List<DaySchedule>? Schedule { get; set; }
}

public sealed class WeekInfo
{
    [JsonPropertyName("当前周次")] public string? CurrentWeek { get; set; }
    [JsonPropertyName("起始周次")] public string? StartWeek { get; set; }
    [JsonPropertyName("结束周次")] public string? EndWeek { get; set; }

    public int CurrentWeekNumber => Parse(CurrentWeek, 1);
    public int StartWeekNumber => Parse(StartWeek, 1);
    public int EndWeekNumber => Parse(EndWeek, 20);

    private static int Parse(string? text, int fallback) =>
        int.TryParse(text?.Trim(), out var value) ? value : fallback;
}

public sealed class DaySchedule
{
    [JsonPropertyName("星期")] public string? DayName { get; set; }
    [JsonPropertyName("节次")] public List<PeriodItem>? Periods { get; set; }
}

public sealed class PeriodItem
{
    [JsonPropertyName("节次名")] public string? PeriodName { get; set; }
    [JsonPropertyName("课程")] public List<Course>? Courses { get; set; }
}

public sealed class Course
{
    [JsonPropertyName("课程名")] public string? Name { get; set; }
    [JsonPropertyName("教师")] public string? Teacher { get; set; }
    [JsonPropertyName("教室")] public string? Room { get; set; }
    /// <summary>`"6-15"`、`"1-16,18"`、`"3"`</summary>
    [JsonPropertyName("周次")] public string? WeekRange { get; set; }
    /// <summary>`0`=每周、`1`=单周、`2`=双周</summary>
    [JsonPropertyName("单双周")] public string? OddEven { get; set; }

    /// <summary>
    /// 周次是否命中。
    ///
    /// 解析失败返回 true（宁可多显示一门课，也不要因为一个畸形"周次"字段把整门课吞掉）。
    /// 注意哨兵值：服务端在**课表周次未知**时会下发 `"1-20"` 之类，正常；
    /// 但偶尔会给 `"0"`，这里按「不在 1..20」自然被 `week in start..end` 判掉。
    /// </summary>
    public bool IsWeekValid(int week)
    {
        var range = WeekRange?.Trim();
        if (string.IsNullOrEmpty(range)) return true;

        try
        {
            if (range.Contains('-'))
            {
                var parts = range.Split('-');
                if (parts.Length < 2) return true;
                var start = int.Parse(parts[0].Trim());
                var end = int.Parse(parts[1].Trim());
                return week >= start && week <= end;
            }

            return week == int.Parse(range);
        }
        catch
        {
            return true;
        }
    }

    public bool IsOddEvenValid(int week) => OddEven?.Trim() switch
    {
        "1" => week % 2 == 1,
        "2" => week % 2 == 0,
        _ => true,
    };
}
