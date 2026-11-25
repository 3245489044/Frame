#nullable enable

using System;
using System.Collections.Generic;

namespace UiBackend.Abstractions;

/// <summary>
/// 内容选择态（多值）：<c>scope × block × facet → 键集</c>。
/// <para>与 <see cref="UiSelectionState"/>（导航选择，单键）<b>分账</b>：两者不共享槽命名空间。</para>
/// </summary>
public sealed record TextSelectionState(IReadOnlyDictionary<string, IReadOnlyList<string>> Selections)
{
    /// <summary>空选择态。</summary>
    public static TextSelectionState Empty { get; } =
        new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));

    /// <summary>是否无任何选择。</summary>
    public bool IsEmpty => Selections.Count == 0;

    /// <summary>取某 facet 的键集（未声明 ⇒ 空集）。</summary>
    public IReadOnlyList<string> Get(string key)
        => Selections.TryGetValue(key, out var keys) ? keys : Array.Empty<string>();
}
