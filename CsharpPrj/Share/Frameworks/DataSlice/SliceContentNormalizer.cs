using System;
using System.Collections.Generic;
using System.Text;

namespace Share.DataSlice;

/// <summary>
/// 内容归一化（W5）：只影响内容哈希，不改变落账原文。
/// <para>用途 = 把 rev/updatedAt/heartbeat 等易变字段从「内容相等」判据中排除（INV-9）。</para>
/// </summary>
public interface ISliceContentNormalizer
{
    string Normalize(string table, string key, string? content);
}

/// <summary>恒等归一化（缺省）。</summary>
public sealed class NullSliceContentNormalizer : ISliceContentNormalizer
{
    public static NullSliceContentNormalizer Instance { get; } = new();

    public string Normalize(string table, string key, string? content) => content ?? string.Empty;
}

/// <summary>
/// Usharp 规范形顶层字段剔除：<c>{ a = 1, rev = 7, nested = { rev = 9 } }</c> ⇒ <c>{ a = 1, nested = { rev = 9 } }</c>。
/// <para>只剔除顶层字段；嵌套字段保持原样（避免把业务字段误删）。非 Usharp 记录形态原样返回。</para>
/// </summary>
public sealed class UsharpFieldExclusionNormalizer : ISliceContentNormalizer
{
    private readonly HashSet<string> _excluded;

    public UsharpFieldExclusionNormalizer(params string[] fields)
    {
        _excluded = new HashSet<string>(fields ?? Array.Empty<string>(), StringComparer.Ordinal);
    }

    public string Normalize(string table, string key, string? content)
    {
        if (string.IsNullOrEmpty(content) || _excluded.Count == 0) return content ?? string.Empty;
        var text = content!;
        if (!TryStrip(text, out var stripped)) return text;
        return stripped;
    }

    private bool TryStrip(string text, out string stripped)
    {
        stripped = text;
        var open = text.IndexOf('{');
        var close = text.LastIndexOf('}');
        if (open < 0 || close <= open) return false;

        var inner = text.Substring(open + 1, close - open - 1);
        var segments = SplitTopLevel(inner, out var allSimple);
        if (!allSimple) return false;

        var kept = new List<string>(segments.Count);
        var removed = false;
        foreach (var segment in segments)
        {
            var trimmed = segment.Trim();
            if (trimmed.Length == 0) continue;
            var eq = FindTopLevelEquals(trimmed);
            if (eq > 0)
            {
                var name = trimmed.Substring(0, eq).Trim();
                if (_excluded.Contains(name))
                {
                    removed = true;
                    continue;
                }
            }

            kept.Add(trimmed);
        }

        if (!removed) return false;
        var body = kept.Count == 0 ? string.Empty : string.Join(", ", kept);
        stripped = "{ " + body + " }";
        return true;
    }

    private static List<string> SplitTopLevel(string inner, out bool allSimple)
    {
        allSimple = true;
        var segments = new List<string>();
        var depth = 0;
        var quote = '\0';
        var start = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var ch = inner[i];
            if (quote != '\0')
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = '\0';
                continue;
            }

            if (ch is '"' or '\'') { quote = ch; continue; }
            if (ch is '{' or '[' or '(') { depth++; continue; }
            if (ch is '}' or ']' or ')') { depth--; continue; }
            if (ch == ',' && depth == 0)
            {
                segments.Add(inner.Substring(start, i - start));
                start = i + 1;
            }
        }

        segments.Add(inner.Substring(start));
        return segments;
    }

    private static int FindTopLevelEquals(string segment)
    {
        var depth = 0;
        var quote = '\0';
        for (var i = 0; i < segment.Length; i++)
        {
            var ch = segment[i];
            if (quote != '\0')
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = '\0';
                continue;
            }

            if (ch is '"' or '\'') { quote = ch; continue; }
            if (ch is '{' or '[' or '(') { depth++; continue; }
            if (ch is '}' or ']' or ')') { depth--; continue; }
            if (ch == '=' && depth == 0) return i;
        }

        return -1;
    }
}
