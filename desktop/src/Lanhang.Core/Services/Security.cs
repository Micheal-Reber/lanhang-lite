using System.Security.Cryptography;
using System.Text;

namespace Lanhang.Core.Services;

/// <summary>
/// 登录密码的 RSA 加密。对应 engine 的 net/Security.kt。
///
/// 公钥与官方 `/configuration/all` 下发的 `password_public_key_rsa` 是同一把（1024 位 SPKI），
/// 加密方式 RSA/PKCS1Padding。**不要改成 OAEP**，服务端只认 PKCS#1 v1.5。
/// </summary>
public static class Security
{
    private const string PublicKeyBase64 =
        "MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDIKS1QzPcybjZp5Z0bVPddrFL93oFu8SQ74r9Epd0BwYNbnKqJfmBR9HLYaF2DkCNvOl23/fR9wm76yHFBso2D0o6jHQE4L5w9eL1pO+aQ1atlmn55h4KP3CkJSAZ5ZBG0OluuwQwrD+mcXlGjrR0d3TxCrBvPZ4g/A4gnL+uHLQIDAQAB";

    public static string EncryptPassword(string plain)
    {
        var keyBytes = Convert.FromBase64String(PublicKeyBase64);
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(keyBytes, out _);
        var cipher = rsa.Encrypt(Encoding.UTF8.GetBytes(plain), RSAEncryptionPadding.Pkcs1);
        return Convert.ToBase64String(cipher);
    }
}
