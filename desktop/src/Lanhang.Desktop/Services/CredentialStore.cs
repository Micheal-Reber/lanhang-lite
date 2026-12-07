using System;
using System.Security.Cryptography;
using System.Text;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 本地密码保管：用 Windows DPAPI（`CryptProtectData`）加密，按当前用户解密。
///
/// 为什么不是自己管密钥（Android 那边是 Keystore）：DPAPI 的密钥由 Windows 托管，
/// 同一台机器换个用户读不出来，重装系统自动失效 —— 正是密码该有的生命周期。
/// </summary>
public sealed class CredentialStore
{
    private const string PasswordKey = "campusNetPasswordCipher";

    private readonly AppStore _store;

    public CredentialStore(AppStore store)
    {
        _store = store;
    }

    /// <summary>加密保存；空串等于清除。返回是否成功</summary>
    public bool SavePassword(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            ClearPassword();
            return true;
        }

        try
        {
            var cipher = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(password), optionalEntropy: null, DataProtectionScope.CurrentUser);
            _store.Set(PasswordKey, Convert.ToBase64String(cipher));
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[credential] 保存失败：{ex.Message}");
            ClearPassword();
            return false;
        }
    }

    public string? LoadPassword()
    {
        var raw = _store.GetString(PasswordKey);
        if (string.IsNullOrEmpty(raw)) return null;

        try
        {
            var plain = ProtectedData.Unprotect(
                Convert.FromBase64String(raw), optionalEntropy: null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            // 换了用户 / 重装系统后解不开，清掉免得每次启动都失败
            ClearPassword();
            return null;
        }
    }

    public void ClearPassword() => _store.Remove(PasswordKey);
}
