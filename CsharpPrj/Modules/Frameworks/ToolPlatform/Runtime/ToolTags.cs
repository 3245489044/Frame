using System;
using System.Collections.Generic;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>标签集合合并唯一实现：Trim + 去空 + OrdinalIgnoreCase 去重（保持首次出现顺序）。</summary>
public static class ToolTags
{
    public static List<string> Merge(IReadOnlyList<string>? existing, params string?[] extra)
    {
        var tags = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var text = value!.Trim();
            if (!tags.Contains(text, StringComparer.OrdinalIgnoreCase)) tags.Add(text);
        }
        if (existing is not null)
        {
            foreach (var tag in existing) Add(tag);
        }
        foreach (var tag in extra) Add(tag);
        return tags;
    }
}