using System.Text.Json.Serialization;

namespace Lanhang.Core.Models;

/// <summary>`GetXnxqList` 的元素</summary>
public sealed class TermInfo
{
    [JsonPropertyName("学期ID")] public string? Id { get; set; }
    [JsonPropertyName("学期名称")] public string? Name { get; set; }
    [JsonPropertyName("当前学期")] public string? Current { get; set; }

    public bool IsCurrent => Current?.Trim() == "1";
}

/// <summary>`GetStudentScore` 的元素（字段名照抄服务端，改了就拿不到数据且不报错）</summary>
public sealed class GradeItem
{
    [JsonPropertyName("课程名称")] public string? CourseName { get; set; }

    /// <summary>服务端有时给数字、有时给字符串</summary>
    [JsonPropertyName("学分")] public double? Credit { get; set; }

    /// <summary>可能是「92」「优」「良」「通过」，所以是字符串</summary>
    [JsonPropertyName("总成绩")] public string? Score { get; set; }

    [JsonPropertyName("课程性质")] public string? Kind { get; set; }
    [JsonPropertyName("课程属性")] public string? Attribute { get; set; }
    [JsonPropertyName("考试方式")] public string? ExamMethod { get; set; }
    [JsonPropertyName("总学时")] public string? Hours { get; set; }
    [JsonPropertyName("课程号")] public string? CourseNo { get; set; }
    [JsonPropertyName("学年学期ID")] public string? TermId { get; set; }

    public double CreditValue => Credit ?? 0;

    /// <summary>界面显示用：4 显示成「4」，3.5 显示成「3.5」</summary>
    public string CreditText => Credit is { } c ? c.ToString("0.#") : "";

    public string ScoreText => Score?.Trim() ?? "";

    /// <summary>只有能解析成数字的成绩才参与加权；「优/良/通过」按字面显示</summary>
    public double? NumericScore => double.TryParse(Score?.Trim(), out var value) ? value : null;
}
