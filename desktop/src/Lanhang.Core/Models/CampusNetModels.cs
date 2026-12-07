namespace Lanhang.Core.Models;

/// <summary>校园网在线状态</summary>
public sealed record NetStatus(
    bool Online,
    string? Username = null,
    /// <summary>带身份域的完整账号名，下线时要用它（服务端按账号名找会话）</summary>
    string? SessionUser = null,
    string? Ip = null,
    long OnlineSeconds = 0,
    long Bytes = 0,
    string? Balance = null)
{
    /// <summary>「2 小时 18 分」这种给人看的时长</summary>
    public string OnlineText
    {
        get
        {
            if (OnlineSeconds <= 0) return "";
            var span = TimeSpan.FromSeconds(OnlineSeconds);
            if (span.TotalHours >= 1) return $"{(int)span.TotalHours} 小时 {span.Minutes} 分";
            return $"{span.Minutes} 分";
        }
    }
}

/// <summary>登录结果：Message 是门户返回的 suc_msg（可能是「已在线」提示），Domain 是命中的身份域</summary>
public sealed record CampusLoginResult(string Message, string Domain);
