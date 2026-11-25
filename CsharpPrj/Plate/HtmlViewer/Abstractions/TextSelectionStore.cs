#nullable enable

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace UiBackend.Abstractions;

/// <summary>
/// 内容选择存储（<c>scope/block/facet</c> → 键集）：多值、排序稳定、去重、revision = 内容指纹。
/// <para>写者唯一（本类）；导航选择仍走 <see cref="UiSelectionStore"/>，两者分账（禁把内容选择塞进导航槽）。</para>
/// <para>层序约束：Plate 不得引用 Share，故本类自带键集归一/摘要（与内核 canonical 口径一致：去空白、去重、序数排序）。</para>
/// </summary>
public sealed class TextSelectionStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private sealed record Entry(IReadOnlyList<string> Keys, string Revision);

    /// <summary>键 = <c>scope + "/" + blockId + "/" + facetId</c>。</summary>
    public static string KeyOf(string scope, string blockId, string facetId)
        => scope + "/" + blockId + "/" + facetId;

    /// <summary>写选择（整集覆写）；返回新 revision。</summary>
    public string Set(string scope, string blockId, string facetId, IReadOnlyList<string> keys)
    {
        var key = KeyOf(scope, blockId, facetId);
        var normalized = NormalizeKeys(keys);
        var revision = RevisionOf(normalized);
        lock (_gate) _entries[key] = new Entry(normalized, revision);
        return revision;
    }

    /// <summary>取选择（未声明 ⇒ 空集）；同时给出 revision（未声明 ⇒ 空串）。</summary>
    public IReadOnlyList<string> Get(string scope, string blockId, string facetId, out string revision)
    {
        var key = KeyOf(scope, blockId, facetId);
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                revision = entry.Revision;
                return entry.Keys;
            }
        }

        revision = string.Empty;
        return Array.Empty<string>();
    }

    /// <summary>清空某作用域（轮次切换 / 重载声明时用）。</summary>
    public void ClearScope(string scope)
    {
        var prefix = scope + "/";
        lock (_gate)
        {
            var stale = new List<string>();
            foreach (var key in _entries.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal)) stale.Add(key);
            }

            foreach (var key in stale) _entries.Remove(key);
        }
    }

    /// <summary>当前全部键（排序稳定；供快照对账）。</summary>
    public IReadOnlyList<string> Keys()
    {
        lock (_gate)
        {
            var keys = new List<string>(_entries.Keys);
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }
    }

    /// <summary>键集规范形态：去空白、去重、序数排序。</summary>
    public static IReadOnlyList<string> NormalizeKeys(IReadOnlyList<string>? keys)
    {
        if (keys is null || keys.Count == 0) return Array.Empty<string>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>(keys.Count);
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            var normalized = key.Trim();
            if (seen.Add(normalized)) list.Add(normalized);
        }

        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <summary>revision = 键集内容指纹（顺序无关）。</summary>
    public static string RevisionOf(IReadOnlyList<string> keys)
    {
        var material = string.Join(",", NormalizeKeys(keys));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}
