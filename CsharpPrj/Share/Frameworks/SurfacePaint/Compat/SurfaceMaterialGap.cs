#nullable enable

using System.Runtime.CompilerServices;
using System.Threading;

namespace Share.SurfacePaint.Compat;

// 材质缺口分类的唯一实现 = Share.SurfacePaint.Materials.SurfaceMaterialGap；
// Compat 不再保留转发别名（同程序集内直连 Materials，避免第二个出口/第二套绑定）。

/// <summary>
/// 「每个控件只记一条」去重器（**唯一实现**）：弱表 + 一次性标记。
/// <para>同时提供「此前记过 miss、现在解析成功」的补记依据（<see cref="Forget"/>），
/// 否则日志里只留失败的快照，会把历史状态误读成当前状态。</para>
/// </summary>
/// <typeparam name="TKey">控件等引用类型键。</typeparam>
public sealed class PerControlOnce<TKey>
    where TKey : class
{
    private static readonly object Marker = new();
    private ConditionalWeakTable<TKey, object> _seen = new();

    /// <summary>标记并返回「首次」（true = 首次需要落日志）。</summary>
    /// <param name="key">键。</param>
    public bool TryMark(TKey key) => _seen.TryAdd(key, Marker);

    /// <summary>是否已标记（兼容别名，语义同 <see cref="IsMarked"/>）。</summary>
    /// <param name="key">键。</param>
    public bool TryGetValue(TKey key, out object? value) => _seen.TryGetValue(key, out value);

    /// <summary>标记（兼容别名，语义同 <see cref="TryMark"/> 的强制版）。</summary>
    /// <param name="key">键。</param>
    /// <param name="value">标记值（本类不消费，保留旧调用形态）。</param>
    public void Add(TKey key, object value) => _seen.Add(key, value);

    /// <summary>是否已标记。</summary>
    /// <param name="key">键。</param>
    public bool IsMarked(TKey key) => _seen.TryGetValue(key, out _);

    /// <summary>撤销标记（解析成功后调用；返回此前是否标记过）。</summary>
    /// <param name="key">键。</param>
    public bool Forget(TKey key) => _seen.Remove(key);

    /// <summary>整体重置（换档/重装配：新一轮计数从零开始）。</summary>
    public void Reset() => Interlocked.Exchange(ref _seen, new ConditionalWeakTable<TKey, object>());
}
