using Lanhang.Core.Domain;
using Lanhang.Core.Models;
using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// 课表规则：连堂合并、跨午休不合并、周次与单双周过滤。
/// 这些规则 Android 端与桌面端共用同一套实现，改错了两端一起错，所以必须有断言。
/// </summary>
public sealed class ScheduleRulesTests
{
    [Fact]
    public void 连堂合并成一块()
    {
        var merged = DayCourses.Merge([new Block("高数", "A101", 1, 2), new Block("高数", "A101", 3, 4)]);

        var block = Assert.Single(merged);
        Assert.Equal((1, 4), (block.Start, block.End));
    }

    [Fact]
    public void 跨午休不合并()
    {
        // 第 4 节后是午休：3-4 与 5-6 虽然是同一门课，也不能合成一整块
        var merged = DayCourses.Merge([new Block("大物", "B203", 3, 4), new Block("大物", "B203", 5, 6)]);

        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public void 不同课程不合并()
    {
        var merged = DayCourses.Merge([new Block("高数", "A101", 1, 2), new Block("英语", "A101", 3, 4)]);

        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public void 合并时保留非空教师()
    {
        var merged = DayCourses.Merge([new Block("高数", "A101", 1, 2), new Block("高数", "A101", 3, 4, "王建国")]);

        Assert.Equal("王建国", Assert.Single(merged).Teacher);
    }

    private static ScheduleData Sample() => new()
    {
        TermId = "2026-2027-1",
        WeekInfo = new WeekInfo { CurrentWeek = "12", StartWeek = "1", EndWeek = "20" },
        Schedule =
        [
            new DaySchedule
            {
                DayName = "星期一",
                Periods =
                [
                    new PeriodItem
                    {
                        PeriodName = "01",
                        Courses =
                        [
                            new Course { Name = "高等数学", Room = "A101", WeekRange = "6-15", OddEven = "0" },
                            new Course { Name = "单周实验", Room = "B203", WeekRange = "1-16", OddEven = "1" },
                        ],
                    },
                ],
            },
        ],
    };

    [Fact]
    public void 第12周双周课被过滤()
    {
        var blocks = DayCourses.Of(Sample(), 0, 12);

        Assert.Single(blocks);
        Assert.Equal("高等数学", blocks[0].Name);
    }

    [Fact]
    public void 第11周单周课出现()
    {
        var blocks = DayCourses.Of(Sample(), 0, 11);

        Assert.Equal(2, blocks.Count);
    }

    [Fact]
    public void 第4周两门课都被过滤()
    {
        // 第 4 周：6-15 还没开始；单周实验是单周，第 4 周是双周
        Assert.Empty(DayCourses.Of(Sample(), 0, 4));
    }

    [Fact]
    public void 第3周只剩单周实验()
    {
        var blocks = DayCourses.Of(Sample(), 0, 3);

        Assert.Single(blocks);
        Assert.Equal("单周实验", blocks[0].Name);
    }

    [Fact]
    public void 没有课的星期返回空表()
    {
        Assert.Empty(DayCourses.Of(Sample(), 5, 12));
    }

    [Theory]
    [InlineData("6-15", 6, true)]
    [InlineData("6-15", 15, true)]
    [InlineData("6-15", 5, false)]
    [InlineData("6-15", 16, false)]
    [InlineData("3", 3, true)]
    [InlineData("3", 4, false)]
    public void 周次区间解析(string range, int week, bool expected)
    {
        var course = new Course { WeekRange = range };

        Assert.Equal(expected, course.IsWeekValid(week));
    }

    [Fact]
    public void 畸形周次按有效处理()
    {
        // 宁可多显示一门课，也不要因为一个畸形字段把整门课吞掉
        Assert.True(new Course { WeekRange = "??" }.IsWeekValid(8));
        Assert.True(new Course { WeekRange = null }.IsWeekValid(8));
    }

    [Theory]
    [InlineData("1", 11, true)]
    [InlineData("1", 12, false)]
    [InlineData("2", 12, true)]
    [InlineData("0", 12, true)]
    public void 单双周过滤(string oddEven, int week, bool expected)
    {
        Assert.Equal(expected, new Course { OddEven = oddEven }.IsOddEvenValid(week));
    }

    [Fact]
    public void 作息表是12节且不重复()
    {
        Assert.Equal(12, PeriodClock.Count);
        Assert.Equal("08:00", PeriodClock.StartText(1));
        Assert.Equal("22:30", PeriodClock.EndText(12));
        Assert.Contains(4, PeriodClock.BreakAfterPeriods);
        Assert.Contains(8, PeriodClock.BreakAfterPeriods);
    }
}
