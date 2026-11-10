using System;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Governance;

/// <summary>
/// 逻辑键派生（纯函数，唯一实现）：由结构事实派生稳定键，供幂等/去重/组键复用。
/// <para>纪律：键成分只取结构事实（作用域/种类/父键/目标/归一化目标），**禁**含时间戳、随机数、
/// 模型自由文本（模型给的 idempotencyKey 只能当附加盐，不得作权威）。</para>
/// </summary>
public static class LogicalKey
{
    /// <summary>派生稳定键（SHA256 前 24 位十六进制）。</summary>
    public static string Of(params string?[] parts)
    {
        var builder = new StringBuilder();
        if (parts is not null)
        {
            foreach (var part in parts)
            {
                builder.Append(part ?? string.Empty);
                builder.Append('\u001f');
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash)[..24].ToLowerInvariant();
    }

    /// <summary>目标归一化（折叠空白 + 去首尾 + 小写）：同义目标必须落同一键。</summary>
    public static string NormalizeGoal(string? goal)
    {
        if (string.IsNullOrWhiteSpace(goal)) return string.Empty;

        var builder = new StringBuilder(goal.Length);
        var lastWasSpace = false;
        foreach (var ch in goal.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace) builder.Append(' ');
                lastWasSpace = true;
                continue;
            }

            builder.Append(char.ToLowerInvariant(ch));
            lastWasSpace = false;
        }

        return builder.ToString();
    }
}
