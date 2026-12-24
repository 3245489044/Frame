using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// 关键词提取单一入口：显式区分两种语义，避免同名 helper 漂移。
/// <list type="bullet">
/// <item><see cref="ExtractBilingual"/>：中英混合语义关键词（ASCII 词元 + 中文二元组），用于作用域解析与任务画像。</item>
/// <item><see cref="ExtractDelimitedTokens"/>：按分隔符切分的检索 token，用于资产检索查询词。</item>
/// </list>
/// </summary>
public static class KeywordExtractor
{
    private static readonly Regex AsciiToken = new(@"[A-Za-z][A-Za-z0-9_.-]{2,}", RegexOptions.Compiled);
    private static readonly Regex CjkRun = new(@"[\u4e00-\u9fff]{2,}", RegexOptions.Compiled);
    private static readonly char[] Delimiters = { ' ', '\n', '\r', '\t', ',', ';', '.', ':', '(', ')', '[', ']', '/', '\\' };

    public static IReadOnlyList<string> ExtractBilingual(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var result = new List<string>();
        void Add(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return;
            var value = token.Trim().ToLowerInvariant();
            if (value.Length < 2 || value.Length > 64) return;
            if (!result.Contains(value, StringComparer.OrdinalIgnoreCase)) result.Add(value);
        }
        foreach (Match match in AsciiToken.Matches(text!)) Add(match.Value);
        foreach (Match match in CjkRun.Matches(text!))
        {
            var run = match.Value;
            if (run.Length <= 8) Add(run);
            for (var i = 0; i + 2 <= run.Length; i++) Add(run.Substring(i, 2));
        }
        return result.Take(64).ToArray();
    }

    public static IReadOnlyList<string> ExtractDelimitedTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        return text.Split(Delimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length >= 2 && t.Length <= 64)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(64)
            .ToArray();
    }
}
