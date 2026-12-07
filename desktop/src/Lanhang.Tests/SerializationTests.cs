using System.Text.Json;
using Lanhang.Core.Models;
using Lanhang.Core.Services;
using Xunit;

namespace Lanhang.Tests;

/// <summary>
/// 与服务器的 JSON 契约。字段名一旦对不上，反序列化会**静默留空**而不报错，
/// 所以每类响应都要有一条断言钉住字段映射。
/// </summary>
public sealed class SerializationTests
{
    [Fact]
    public void 登录响应解析()
    {
        const string json = """
        {"code":10000,"msg":"ok","result":{"token":"t","staff":{"id":"1","name":"张三","staff_no":"2023010101@stu.nchu.edu.cn"}}}
        """;

        var envelope = JsonSerializer.Deserialize<ApiEnvelope>(json, RceJson.Options);
        var login = envelope!.Result!.Value.Deserialize<LoginInfo>(RceJson.Options);

        Assert.Equal("t", login!.Token);
        Assert.Equal("张三", login.Staff!.Name);
        Assert.Equal("1", login.Staff.Id);
    }

    [Fact]
    public void 学号要剥掉邮箱后缀()
    {
        // /staffs/batch 对部分学生返回的是完整邮箱，直接当学号显示会把邮箱印在界面上
        var staff = new StaffInfo { StaffNo = "2023010101@stu.nchu.edu.cn" };

        Assert.Equal("2023010101", staff.StudentNo);
    }

    [Fact]
    public void 学号缺失时回落到code字段()
    {
        var staff = new StaffInfo { StaffNo = null, Code = "T2023" };

        Assert.Equal("T2023", staff.StudentNo);
    }

    [Fact]
    public void 课表中文键解析()
    {
        const string json = """
        {"code":0,"msg":"ok","data":{"xnxqId":"2026-2027-1",
         "week":{"当前周次":"12","起始周次":"1","结束周次":"20"},
         "schedule":[{"星期":"星期一","节次":[{"节次名":"05","课程":[
            {"课程名":"高等数学","教师":"王建国","教室":"A101","周次":"6-15","单双周":"0"}]}]}]}}
        """;

        var response = JsonSerializer.Deserialize<ScheduleResponse>(json, RceJson.Options)!;

        Assert.Equal(0, response.Code);
        Assert.Equal("2026-2027-1", response.Data!.TermId);
        Assert.Equal(12, response.Data.WeekInfo!.CurrentWeekNumber);

        var course = response.Data.Schedule![0].Periods![0].Courses![0];
        Assert.Equal("高等数学", course.Name);
        Assert.Equal("A101", course.Room);
        Assert.Equal("6-15", course.WeekRange);
    }

    [Fact]
    public void 学分既接受数字也接受字符串()
    {
        const string numeric = """{"课程名称":"高数","学分":4,"总成绩":"92","课程性质":"必修"}""";
        const string textual = """{"课程名称":"体育","学分":"1.5","总成绩":"优","课程性质":"必修"}""";

        var a = JsonSerializer.Deserialize<GradeItem>(numeric, RceJson.Options)!;
        var b = JsonSerializer.Deserialize<GradeItem>(textual, RceJson.Options)!;

        Assert.Equal(4, a.CreditValue);
        Assert.Equal(92, a.NumericScore);
        Assert.Equal(1.5, b.CreditValue);
        // 「优」不是数字，不参与加权
        Assert.Null(b.NumericScore);
        Assert.Equal("优", b.ScoreText);
    }

    [Fact]
    public void 配置接口解析出公钥与办事大厅地址()
    {
        const string json = """
        {"code":10000,"result":{"features":{"security":{"password_public_key_rsa":"MIGf"},
         "work":{"enable":true,"url":"https://nginx-1.app.nchu.edu.cn/workbench/application.html"}}}}
        """;

        var envelope = JsonSerializer.Deserialize<ApiEnvelope>(json, RceJson.Options);
        var config = envelope!.Result!.Value.Deserialize<ConfigInfo>(RceJson.Options)!;

        Assert.Equal("MIGf", config.Features!.Security!.PasswordPublicKeyRsa);
        Assert.Equal("https://nginx-1.app.nchu.edu.cn/workbench/application.html", config.Features.Work!.Url);
    }
}
