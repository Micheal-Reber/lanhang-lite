using System;
using System.Collections.Generic;
using System.Linq;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Lanhang.Desktop.Helpers;

/// <summary>
/// 把「每天有哪些课」画成 7×12 网格。
///
/// 这是纯 View 层职责（创建 Control、设 Grid 坐标），所以放在 Helpers 而不是 ViewModel：
/// ViewModel 不该知道 Button 和 Grid 的存在，但它产出的 <see cref="Block"/> 决定这里的布局。
///
/// 关键点：每门课是一个真正的 Button —— 悬停、按下、焦点框、Tab 可达、Enter 激活、
/// 读屏朗读全部由控件模板自带（见 docs/windows-ui-spec.md §5.1）。
/// </summary>
public static class ScheduleGridRenderer
{
    public const double TimeColumnWidth = 60;
    public const double DayColumnWidth = 146;
    public const double HeaderHeight = 34;
    public const double PeriodRowHeight = 46;

    /// <summary>课程色板：8 个中等明度色相，亮/暗主题下都能压在卡片底上读得清</summary>
    private static readonly Color[] CourseColors =
    [
        Color.FromArgb(255, 0x2B, 0x7A, 0xB8),
        Color.FromArgb(255, 0x2E, 0x8B, 0x74),
        Color.FromArgb(255, 0xC2, 0x61, 0x2F),
        Color.FromArgb(255, 0x6B, 0x5A, 0xA6),
        Color.FromArgb(255, 0xB8, 0x47, 0x7E),
        Color.FromArgb(255, 0xB0, 0x80, 0x20),
        Color.FromArgb(255, 0x4F, 0x8A, 0x3A),
        Color.FromArgb(255, 0xB0, 0x4A, 0x4A),
    ];

    public static void Render(Grid host, IReadOnlyList<IReadOnlyList<Block>> days)
    {
        host.Children.Clear();
        host.ColumnDefinitions.Clear();
        host.RowDefinitions.Clear();

        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TimeColumnWidth) });
        for (var i = 0; i < 7; i++)
        {
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(DayColumnWidth) });
        }

        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        for (var i = 0; i < PeriodClock.Count; i++)
        {
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PeriodRowHeight) });
        }

        var today = TodayIndex();

        AddDayHeaders(host, today);
        AddTodayTint(host, today);
        AddTimeColumn(host);
        AddGridLines(host);
        AddCourses(host, days);
    }

    private static int TodayIndex() => ((int)DateTime.Now.DayOfWeek + 6) % 7;

    private static Style Res(string key) => (Style)Application.Current.Resources[key];

    private static void AddDayHeaders(Grid host, int today)
    {
        for (var d = 0; d < 7; d++)
        {
            var label = new TextBlock
            {
                Text = DayCourses.DayName(d),
                Style = Res(d == today ? "DayHeaderTodayStyle" : "DayHeaderStyle"),
            };
            Grid.SetColumn(label, d + 1);
            Grid.SetRow(label, 0);
            host.Children.Add(label);
        }
    }

    private static void AddTodayTint(Grid host, int today)
    {
        var tint = new Border
        {
            Background = (Brush)Application.Current.Resources["SubtleFillColorTertiaryBrush"],
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(2, 2, 2, 2),
        };
        Grid.SetColumn(tint, today + 1);
        Grid.SetRow(tint, 1);
        Grid.SetRowSpan(tint, PeriodClock.Count);
        host.Children.Add(tint);
    }

    private static void AddTimeColumn(Grid host)
    {
        for (var p = 0; p < PeriodClock.Count; p++)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = (p + 1).ToString("00"),
                Style = Res("PeriodNumberStyle"),
            });
            stack.Children.Add(new TextBlock
            {
                Text = PeriodClock.StartText(p + 1) ?? "",
                Style = Res("TimeLabelStyle"),
            });

            Grid.SetColumn(stack, 0);
            Grid.SetRow(stack, p + 1);
            host.Children.Add(stack);
        }
    }

    private static void AddGridLines(Grid host)
    {
        var lineBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];

        for (var r = 1; r <= PeriodClock.Count; r++)
        {
            var line = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = lineBrush,
                Opacity = 0.7,
            };
            Grid.SetRow(line, r);
            Grid.SetColumn(line, 0);
            Grid.SetColumnSpan(line, 8);
            host.Children.Add(line);
        }

        for (var c = 1; c < 7; c++)
        {
            var line = new Border
            {
                Width = 1,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = lineBrush,
                Opacity = 0.7,
            };
            Grid.SetColumn(line, c);
            Grid.SetRow(line, 0);
            Grid.SetRowSpan(line, PeriodClock.Count + 1);
            host.Children.Add(line);
        }
    }

    private static void AddCourses(Grid host, IReadOnlyList<IReadOnlyList<Block>> days)
    {
        for (var day = 0; day < days.Count; day++)
        {
            foreach (var block in days[day])
            {
                var button = new Button
                {
                    Style = Res("CourseCardButtonStyle"),
                    Margin = new Thickness(3, 2, 3, 2),
                    Content = BuildCourseContent(block),
                };

                AutomationProperties.SetName(button,
                    $"{block.Name}，{DayCourses.DayName(day)} 第 {block.Start} 至 {block.End} 节" +
                    (string.IsNullOrEmpty(block.Room) ? "" : $"，{block.Room}"));
                ToolTipService.SetToolTip(button, BuildTooltip(block, day));

                Grid.SetColumn(button, day + 1);
                Grid.SetRow(button, block.Start);
                Grid.SetRowSpan(button, Math.Max(1, block.End - block.Start + 1));
                host.Children.Add(button);
            }
        }
    }

    private static string BuildTooltip(Block block, int day)
    {
        var parts = new List<string>
        {
            block.Name,
            $"{DayCourses.DayName(day)} {PeriodClock.RangeText(block.Start, block.End)}",
        };
        if (!string.IsNullOrEmpty(block.Room)) parts.Add(block.Room);
        if (!string.IsNullOrEmpty(block.Teacher)) parts.Add(block.Teacher);
        return string.Join("\n", parts);
    }

    /// <summary>左侧 3px 课程色条 + 课程名 + 教室</summary>
    private static Grid BuildCourseContent(Block block)
    {
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bar = new Border
        {
            Background = new SolidColorBrush(ColorFor(block.Name)),
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(2, 4, 0, 4),
        };
        Grid.SetColumn(bar, 0);
        root.Children.Add(bar);

        var text = new StackPanel { Margin = new Thickness(8, 6, 6, 6), Spacing = 2 };
        text.Children.Add(new TextBlock { Text = block.Name, Style = Res("CellTitleStyle") });
        if (!string.IsNullOrWhiteSpace(block.Room))
        {
            text.Children.Add(new TextBlock { Text = block.Room, Style = Res("CellSubtitleStyle") });
        }

        Grid.SetColumn(text, 1);
        root.Children.Add(text);

        return root;
    }

    /// <summary>课程配色按课名哈希：同一门课在两端颜色一致（Android 侧也是这个规则）</summary>
    private static Color ColorFor(string name)
    {
        var hash = 0;
        foreach (var ch in name) hash = (hash * 31 + ch) & 0x7FFFFFFF;
        return CourseColors[hash % CourseColors.Length];
    }
}
