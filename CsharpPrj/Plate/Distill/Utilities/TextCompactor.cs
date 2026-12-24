using System;

namespace Plate.Distill;

/// <summary>通用文本压缩：折叠换行空白并保留头尾的有界截断。</summary>
public static class TextCompactor
{
    public static string CompactMiddle(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text) || max <= 0) return string.Empty;
        var compact = text!.Replace("\r", " ").Replace("\n", " ").Trim();
        if (compact.Length <= max) return compact;
        if (max <= 16) return compact[..max];
        var head = (max - 5) * 2 / 3;
        var tail = max - 5 - head;
        return compact[..head] + " ... " + compact[^tail..];
    }
}
