using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>幂等键通用构造：调用方提供前缀与组成片段，统一 SHA-256 截断口径。</summary>
public static class JobIdempotencyKey
{
    public static string FromRaw(string prefix, string? raw, int hashLength = 32)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var length = Math.Clamp(hashLength, 1, 64);
        return prefix + DigestKit.Sha256Hex(raw)[..length];
    }

    public static string FromParts(string prefix, IEnumerable<string?> parts, int hashLength = 32)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var raw = string.Join("|", parts.Select(static part => part ?? string.Empty));
        return FromRaw(prefix, raw, hashLength);
    }
}
