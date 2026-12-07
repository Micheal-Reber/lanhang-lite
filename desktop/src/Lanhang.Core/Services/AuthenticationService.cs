using System.Net.Http;

namespace Lanhang.Core.Services;

/// <summary>
/// 登录业务：登录、登录态探测、退出。
///
/// 放在服务层而不是 ViewModel：错误码到中文文案的映射属于业务规则，
/// 换个界面（比如以后做个 CLI）也应该复用同一套话术。
/// </summary>
public sealed class AuthenticationService
{
    private readonly RceApi _rce;
    private readonly Session _session;
    private readonly CookieJar _cookies;

    public AuthenticationService(RceApi rce, Session session, CookieJar cookies)
    {
        _rce = rce;
        _session = session;
        _cookies = cookies;
    }

    /// <returns>成功返回 null，失败返回给人看的错误</returns>
    public async Task<string?> SignInAsync(string username, string password, CancellationToken ct = default)
    {
        try
        {
            await _rce.LoginAsync(username, password, _session.DeviceId, ct).ConfigureAwait(false);
            return null;
        }
        catch (ApiException ex)
        {
            return Translate(ex);
        }
        catch (HttpRequestException ex)
        {
            return $"网络不可达：{ex.Message}（先确认连着校园网或能访问学校服务）";
        }
        catch (TaskCanceledException)
        {
            return "请求超时，请检查网络后重试";
        }
        catch (Exception ex)
        {
            return $"登录失败：{ex.Message}";
        }
    }

    public Task<bool> ProbeAsync(CancellationToken ct = default) => _rce.ProbeLoginAsync(ct);

    public void SignOut()
    {
        _session.Clear();
        _cookies.Clear();
    }

    private static string Translate(ApiException ex) => ex.Code switch
    {
        // 服务端对错误密码与不存在账号返回同一类，别自己编「账号不存在」
        10001 => "账号或密码不正确",
        10003 => "账号不可用（可能被停用）",
        10010 => "请求参数有误",
        _ => string.IsNullOrWhiteSpace(ex.Message) ? $"登录失败（{ex.Code}）" : ex.Message,
    };
}
