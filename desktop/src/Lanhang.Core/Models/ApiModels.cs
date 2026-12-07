using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lanhang.Core.Models;

/// <summary>
/// 主 API 的响应外壳：`{"code":10000,"msg":"..","result":..}`。
///
/// 成功码是 **10000**（课表 miniapp 那边是 0，别混）。`result` 的类型因接口而异，
/// 所以这里只留 JsonElement，由调用方按接口反序列化。
/// </summary>
public sealed class ApiEnvelope
{
    [JsonPropertyName("code")] public int? Code { get; set; }
    [JsonPropertyName("msg")] public string? Msg { get; set; }
    [JsonPropertyName("result")] public JsonElement? Result { get; set; }
}

public sealed class RawTokenEnvelope
{
    [JsonPropertyName("code")] public int? Code { get; set; }
    /// <summary>注意：这里就是字符串本身，不是嵌套对象</summary>
    [JsonPropertyName("result")] public string? Result { get; set; }
}

public sealed class LoginInfo
{
    [JsonPropertyName("token")] public string? Token { get; set; }
    [JsonPropertyName("staff")] public StaffInfo? Staff { get; set; }
    [JsonPropertyName("user_type")] public int? UserType { get; set; }
}

public sealed class StaffInfo
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("mobile")] public string? Mobile { get; set; }
    [JsonPropertyName("company_id")] public string? CompanyId { get; set; }
    [JsonPropertyName("depart_id")] public string? DepartId { get; set; }
    [JsonPropertyName("depart_name")] public string? DepartName { get; set; }
    [JsonPropertyName("portrait_url")] public string? PortraitUrl { get; set; }
    [JsonPropertyName("portrait_big_url")] public string? PortraitBigUrl { get; set; }
    [JsonPropertyName("staff_no")] public string? StaffNo { get; set; }
    [JsonPropertyName("email")] public string? Email { get; set; }

    /// <summary>
    /// 头像地址：**大图优先，缩略图兜底**（与 Android 的 StaffBrief.bestPortrait 一致）。
    /// 两个接口都会返回 `portrait_url` / `portrait_big_url`，但单接口对部分账号会给空串。
    /// </summary>
    /// <summary>
    /// 列表/卡片的头像：**缩略图优先**（thumbnail 约几 KB），大图兜底。
    /// 时间线一屏十几个人，用 HD 图会白白拉几 MB。
    /// </summary>
    public string ThumbPortrait =>
        !string.IsNullOrWhiteSpace(PortraitUrl) ? PortraitUrl!
        : !string.IsNullOrWhiteSpace(PortraitBigUrl) ? PortraitBigUrl!
        : "";

    public string BestPortrait =>
        !string.IsNullOrWhiteSpace(PortraitBigUrl) ? PortraitBigUrl!
        : !string.IsNullOrWhiteSpace(PortraitUrl) ? PortraitUrl!
        : "";

    /// <summary>
    /// 学号 / 工号，**已去掉邮箱后缀**。
    ///
    /// `/staffs/batch` 对部分学生返回的 staff_no 是完整邮箱
    /// （实测 `学号@stu.nchu.edu.cn`），直接渲染会把邮箱当学号显示。
    /// 凡是「给人看的学号」都用这个，不要用 StaffNo。
    /// </summary>
    public string? StudentNo
    {
        get
        {
            var raw = StaffNo ?? Code;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var cut = raw.Split('@')[0].Trim();
            return cut.Length == 0 ? null : cut;
        }
    }
}

/// <summary>
/// `GET /api/staffs/{id}` 的返回：比 batch 多出纯数字学号、班级/院系、班主任（辅导员）。
/// 注意 `org` / `userOrgencode` 在本校实测为空，能显示的只有 `depart_name`。
/// </summary>
public sealed class StaffDetail
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("staff_no")] public string? StaffNo { get; set; }
    [JsonPropertyName("depart_name")] public string? DepartName { get; set; }
    [JsonPropertyName("email")] public string? Email { get; set; }
    [JsonPropertyName("mobile")] public string? Mobile { get; set; }
    [JsonPropertyName("tel")] public string? Tel { get; set; }
    [JsonPropertyName("org")] public string? Org { get; set; }
    [JsonPropertyName("officename")] public string? OfficeName { get; set; }
    [JsonPropertyName("classTeacherUsername")] public string? ClassTeacherUsername { get; set; }
    [JsonPropertyName("portrait_url")] public string? PortraitUrl { get; set; }
    [JsonPropertyName("portrait_big_url")] public string? PortraitBigUrl { get; set; }

    /// <summary>这个接口给的是纯数字学号（batch 给的是邮箱形式）</summary>
    public string PureStaffNo
    {
        get
        {
            var value = StaffNo ?? "";
            var at = value.IndexOf('@');
            return at > 0 ? value[..at] : value;
        }
    }

    public string Portrait =>
        !string.IsNullOrWhiteSpace(PortraitBigUrl) ? PortraitBigUrl!
        : !string.IsNullOrWhiteSpace(PortraitUrl) ? PortraitUrl!
        : "";
}

public sealed class ConfigInfo
{
    [JsonPropertyName("features")] public ConfigFeatures? Features { get; set; }

    public sealed class ConfigFeatures
    {
        [JsonPropertyName("security")] public ConfigSecurity? Security { get; set; }
        [JsonPropertyName("work")] public ConfigWork? Work { get; set; }
        [JsonPropertyName("media")] public MediaServerInfo? Media { get; set; }
    }

    public sealed class ConfigSecurity
    {
        [JsonPropertyName("password_public_key_rsa")] public string? PasswordPublicKeyRsa { get; set; }
    }

    public sealed class ConfigWork
    {
        [JsonPropertyName("enable")] public bool? Enable { get; set; }
        [JsonPropertyName("url")] public string? Url { get; set; }
    }
}

public static class RceJson
{
    /// <summary>
    /// 服务端的字段名有中文（课表）、也有 snake_case，且同名字段偶尔给字符串数字，
    /// 所以统一 CaseInsensitive + 允许字符串读数字。
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}
