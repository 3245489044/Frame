#nullable enable

using System;
using System.Collections.Generic;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 整窗合成前的**唯一排序执行点**：把「键 → 几何」按快照声明顺序排成落笔序列。
/// <para>为什么必须有这一层：<see cref="SurfaceWindowComposition.Compose"/> 只按传入列表的先后落笔，
/// 而载体侧的卡片表来自弱表/控件树（枚举序未定义）。声明顺序的唯一真源是
/// <see cref="SurfaceFrameSnapshot.OrderedKeys"/>，因此排序只能发生在这里一次，
/// 下游（合成器）继续不自算排序，载体侧也不再提供任何顺序（只给几何）。</para>
/// <para>判据（可失败）：<see cref="Result.Unordered"/> 必须为 0。它只在「载体有卡、声明表里没有该键」时增长，
/// 也就是顺序出现第二根的唯一痕迹；把它计数而不是静默追加，是为了让「又绕回枚举序」可被读数抓到。</para>
/// </summary>
internal static class SurfacePresentOrder
{
    /// <summary>按声明顺序排好的落笔序列 + 两条判据计数。</summary>
    /// <param name="Cards">落笔序列（声明序的子序列；声明表里没有的卡不进入）。</param>
    /// <param name="Ordered">来自声明表的条目数。</param>
    /// <param name="Unordered">不在声明表里的条目数（必须为 0）。</param>
    internal readonly record struct Result(List<SurfaceComposedCard> Cards, int Ordered, int Unordered);

    /// <summary>按 <see cref="SurfaceFrameSnapshot.OrderedKeys"/> 排序（每键只落一次）。</summary>
    /// <param name="snapshot">窗口帧快照（提供声明顺序）。</param>
    /// <param name="byKey">载体侧几何（键 → 合成输入；不含顺序）。</param>
    internal static Result Of(
        SurfaceFrameSnapshot snapshot, IReadOnlyDictionary<string, SurfaceComposedCard> byKey)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(byKey);

        var keys = snapshot.OrderedKeys;
        var cards = new List<SurfaceComposedCard>(Math.Min(keys.Count, byKey.Count));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = 0;
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            if (!seen.Add(key)) continue;
            if (!byKey.TryGetValue(key, out var card)) continue;
            cards.Add(card);
            ordered++;
        }

        // 声明表外的键：计数但不落笔（落笔等于承认载体枚举序是第二套顺序真源）。
        var unordered = 0;
        foreach (var key in byKey.Keys)
        {
            if (!seen.Contains(key)) unordered++;
        }

        return new Result(cards, ordered, unordered);
    }
}
