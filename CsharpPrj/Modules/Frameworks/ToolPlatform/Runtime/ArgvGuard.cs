using System;
using System.Collections.Generic;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// 命令行参数守卫：与 PowerShell 参数解析同口径（大小写不敏感、支持前缀缩写），禁止子命令绕过黑名单。
/// </summary>
public static class ArgvGuard
{
    public static bool MatchesBlockedToken(string? token, IReadOnlyList<string> blockedTokens)
    {
        var flag = NormalizeFlag(token);
        if (flag.Length == 0) return false;
        for (var i = 0; i < blockedTokens.Count; i++)
        {
            var blocked = NormalizeFlag(blockedTokens[i]);
            if (blocked.Length == 0) continue;
            if (flag == blocked) return true;
            if (flag.Length >= 3 && blocked.StartsWith(flag, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static bool ContainsCommand(IReadOnlyList<string> allowedCommands, string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        var text = token!.Trim();
        for (var i = 0; i < allowedCommands.Count; i++)
        {
            if (string.Equals(allowedCommands[i], text, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static string NormalizeFlag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var text = raw!.Trim();
        var sep = text.IndexOfAny(new[] { ':', '=' });
        if (sep > 0) text = text[..sep];
        var trimmed = text.TrimStart('-', '/').Trim();
        return trimmed.ToLowerInvariant();
    }
}
