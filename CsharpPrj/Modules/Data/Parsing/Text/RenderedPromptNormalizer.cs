using System;

namespace Modules.Parsing.Text;

/// <summary>已渲染提示词归一化：剥离前置 module/context 块与 [agent-tool] 尾标记（BCL-only，文本层通用原语）。</summary>
public static class RenderedPromptNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var value = text!.Trim();
        if (value.StartsWith("[module id=", StringComparison.Ordinal))
        {
            var end = value.IndexOf("[/module]", StringComparison.Ordinal);
            if (end >= 0) value = value.Substring(end + 9).TrimStart();
        }
        if (value.StartsWith("[context ", StringComparison.Ordinal))
        {
            var end = value.IndexOf("[/context]", StringComparison.Ordinal);
            if (end >= 0) value = value.Substring(end + 10).TrimStart();
        }
        var marker = value.IndexOf("[agent-tool]", StringComparison.Ordinal);
        if (marker >= 0) value = value.Substring(0, marker);
        return value.Trim();
    }
}
