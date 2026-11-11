#nullable enable

using System.Runtime.CompilerServices;
using System.Threading;

namespace Share.SurfacePaint.Compat;

/// <summary>
/// 材质缺口分类的**兼容转发别名**（唯一实现 = <see cref="Materials.SurfaceMaterialGap"/>）。
/// <para>本类型只许出现转发调用，禁任何判定/拼写/描述逻辑：Compat 一旦自持一份，框架词表与兼容词表就会再次分叉。</para>
/// <para>收尾（P6）时删除本类型，调用方改 <c>using Share.SurfacePaint.Materials;</c>。</para>
/// </summary>
public static class SurfaceMaterialGap
{
    /// <summary>转发 <see cref="Materials.SurfaceMaterialGap.Classify"/>。</summary>
    public static Materials.SurfaceGapKind Classify(
        bool declaredHit,
        bool familySlotHit,
        bool catalogContainerHit,
        bool catalogHasBackgroundSlot,
        int catalogCount,
        bool propertyChannel)
        => Materials.SurfaceMaterialGap.Classify(
            declaredHit, familySlotHit, catalogContainerHit, catalogHasBackgroundSlot, catalogCount, propertyChannel);

    /// <summary>转发 <see cref="Materials.SurfaceMaterialGap.Code"/>。</summary>
    public static string Code(Materials.SurfaceGapKind kind)
        => Materials.SurfaceMaterialGap.Code(kind);

    /// <summary>转发 <see cref="Materials.SurfaceMaterialGap.IsGap"/>。</summary>
    public static bool IsGap(Materials.SurfaceGapKind kind)
        => Materials.SurfaceMaterialGap.IsGap(kind);

    /// <summary>转发 <see cref="Materials.SurfaceMaterialGap.Describe"/>。</summary>
    public static string Describe(
        Materials.SurfaceGapKind kind, int declaredCount, string? familySlot, string? catalogKey, int catalogCount)
        => Materials.SurfaceMaterialGap.Describe(kind, declaredCount, familySlot, catalogKey, catalogCount);
}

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
