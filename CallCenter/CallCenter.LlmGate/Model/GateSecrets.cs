using System.Security.Cryptography;
using System.Text;

namespace CallCenter.LlmGate.Model;

/// <summary>
/// 上游 key 的非可逆指纹 —— 密钥单源的唯一对外形态：界面靠它核对「存的是哪一个 key」，原文永不回显。
/// 判据载体 = SHA-256(UTF8(key)) 前 8 位小写十六进制；空/空白 key ⇒ null（= 未配置，不冒充空串）。
/// </summary>
public static class GateSecrets
{
    public const int FingerprintChars = 8;

    public static string? Fingerprint(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return null;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
        return Convert.ToHexString(hash)[..FingerprintChars].ToLowerInvariant();
    }
}
