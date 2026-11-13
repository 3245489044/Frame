#nullable enable

using System.Collections.Generic;

namespace UiBackend;

/// <summary>
/// CSS 值序列拼接单点（**纯语法，零领域词**）：逗号列表 / 空白列表。
/// <para>只做分隔与空项跳过；层序、反转、条件发射等语义由调用方负责
/// （本件不认任何图层/材质/主题概念）。</para>
/// </summary>
public static class CssValueList
{
    /// <summary>逗号列表（<c>a, b</c>；空项跳过）。</summary>
    public static string Join(IEnumerable<string?>? items) => Join(items, ", ");

    /// <summary>空白列表（<c>a b</c>；空项跳过）。</summary>
    public static string JoinSpace(IEnumerable<string?>? items) => Join(items, " ");

    private static string Join(IEnumerable<string?>? items, string separator)
    {
        if (items is null) return string.Empty;

        var kept = new List<string>();
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            kept.Add(item!.Trim());
        }

        return string.Join(separator, kept);
    }
}
