using System;
using System.Globalization;
using System.Text;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>通用文本基元：截断（代理对安全）、稳定键清洗（非法字符/截断时附原值哈希后缀防碰撞）、culture 不变格式化。</summary>
public static class TextHelpers
{
    /// <summary>culture 不变插值格式化（数值/日期/告警文本统一走此入口，避免区域设置漂移）。</summary>
    public static string Invariant(FormattableString value)
        => value.ToString(CultureInfo.InvariantCulture);

    public static string Of(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Of(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// 拼接文本段：跳过 null 元素，空串保留；非 null 段之间插入 <paramref name="separator"/>（空值策略在此统一）。
    /// </summary>
    public static string Join(string separator, params ReadOnlySpan<string?> parts)
    {
        var sb = new StringBuilder();
        var first = true;
        foreach (var part in parts)
        {
            if (part is null) continue;
            if (!first) sb.Append(separator);
            sb.Append(part);
            first = false;
        }
        return sb.ToString();
    }

    public static string Truncate(string? text, int max, string suffix = "…")
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        if (max <= 0 || text!.Length <= max) return text;
        var cut = max;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
        return text.Substring(0, cut) + suffix;
    }

    public static string SanitizeKey(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var raw = value!.Trim();
        var limit = Math.Max(1, maxLength);
        var sb = new StringBuilder(Math.Min(raw.Length, limit));
        foreach (var c in raw)
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_');
            if (sb.Length >= limit) break;
        }
        var sanitized = sb.ToString().Trim('.', '_', '-');
        if (sanitized.Length == raw.Length && string.Equals(sanitized, raw, StringComparison.Ordinal))
            return sanitized;

        var hash = ContentDigest.Sha256Hex(raw)[..8];
        var budget = Math.Max(1, limit - hash.Length - 1);
        if (sanitized.Length > budget) sanitized = sanitized[..budget].TrimEnd('.', '_', '-');
        return sanitized.Length == 0 ? hash : sanitized + "-" + hash;
    }

    /// <summary>保留 Unicode 字母数字的 journal/目录键清洗（与历史 journal 目录名兼容，不加哈希）。</summary>
    public static string SanitizeJournalKey(string? taskKey, int maxLength = 120)
    {
        var raw = taskKey ?? string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' ? ch : '_');
        var text = sb.ToString().Trim('.');
        if (text.Length == 0) text = "unknown";
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    /// <summary>ASCII 文件键清洗：仅保留 [A-Za-z0-9_.-]，其余替换为 '_'（不含哈希后缀）。</summary>
    public static string SanitizeAsciiKey(string? value, int maxLength = int.MaxValue)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var raw = value!;
        var limit = Math.Max(1, maxLength);
        var sb = new StringBuilder(Math.Min(raw.Length, limit));
        foreach (var c in raw)
        {
            if (sb.Length >= limit) break;
            sb.Append(c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-' or '.'
                ? c
                : '_');
        }
        return sb.ToString();
    }
}
