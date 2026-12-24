using System;
using System.Collections.Generic;
using System.Text;

namespace Plate.Distill;

public sealed record ReferenceCandidate(string? Id, string? SourceRef, string? Path, string? Summary);

/// <summary>直接引用归因：在回答文本/变更路径集合中匹配候选记录的 ID、来源、路径与摘要片段。</summary>
public static class ReferenceAttribution
{
    public static bool Matches(
        ReferenceCandidate candidate,
        string rawAnswer,
        string normalizedAnswer,
        IReadOnlySet<string> normalizedPaths)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(normalizedPaths);
        if (!string.IsNullOrWhiteSpace(candidate.Id)
            && rawAnswer.Contains(candidate.Id!, StringComparison.OrdinalIgnoreCase))
            return true;
        var sourceNorm = NormalizeText(candidate.SourceRef);
        if (sourceNorm.Length >= 6 && normalizedAnswer.Contains(sourceNorm, StringComparison.Ordinal))
            return true;
        var pathNorm = NormalizePath(candidate.Path);
        if (pathNorm.Length >= 4
            && (normalizedPaths.Contains(pathNorm) || normalizedAnswer.Contains(pathNorm, StringComparison.Ordinal)))
            return true;
        var summaryNorm = NormalizeText(candidate.Summary);
        if (summaryNorm.Length >= 16 && normalizedAnswer.Length >= 16)
        {
            var last = summaryNorm.Length - 16;
            var starts = new[] { 0, last / 3, (last * 2) / 3, last };
            foreach (var start in starts.Distinct())
            {
                if (normalizedAnswer.Contains(summaryNorm.Substring(start, 16), StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    public static string NormalizeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var builder = new StringBuilder(value!.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }

    public static string NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var text = value!.Replace('\\', '/').Trim().ToLowerInvariant();
        while (text.StartsWith("./", StringComparison.Ordinal)) text = text[2..];
        return text;
    }
}
