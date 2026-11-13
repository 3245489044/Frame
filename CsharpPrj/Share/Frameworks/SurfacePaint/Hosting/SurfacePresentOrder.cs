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

    /// <summary>
    /// 声明名次表：<see cref="SurfaceFrameSnapshot.OrderedKeys"/> 上「键 → 名次」的**纯派生量**，
    /// 也是全仓唯一定义（绘制补带、顺序判据、飞行层排名都只能查这一份）。
    /// <para>为什么未知键要给两种显式查询：消费点对「键不在声明表」的语义本来就不同——绘制补带要
    /// 「排最后」（<see cref="RankOrLast"/>），顺序判据要「不可比」（<see cref="TryRank"/> 返回 false）。
    /// 把两种语义命名出来，调用点就不能再各自约定魔数（<see cref="int.MaxValue"/> / -1 / false 各一套），
    /// 也不会出现「同名派生量、相反含义」的第二套约定（«axioms:Strategy.SingleImplementation»）。</para>
    /// </summary>
    internal readonly struct Ranks
    {
        private readonly Dictionary<string, int>? _byKey;

        private Ranks(Dictionary<string, int> byKey) => _byKey = byKey;

        /// <summary>按声明序建一次表；重复键只取**首个**名次（与 <see cref="Of"/> 的「每键只落一次」同口径）。</summary>
        /// <param name="order">声明顺序（null/空 ⇒ 空表）。</param>
        internal static Ranks Of(IReadOnlyList<string>? order)
        {
            if (order is null || order.Count == 0) return default;
            var byKey = new Dictionary<string, int>(order.Count, StringComparer.Ordinal);
            for (var i = 0; i < order.Count; i++) byKey.TryAdd(order[i], i);
            return new Ranks(byKey);
        }

        /// <summary>「不可比」查询：键不在声明表 ⇒ false（<paramref name="rank"/> 置 -1，调用方不得当 0 用）。</summary>
        /// <param name="key">卡键（<c>SurfaceAmbient.IdOf</c> 的冻结名）。</param>
        /// <param name="rank">声明名次；不可比时为 -1。</param>
        internal bool TryRank(string key, out int rank)
        {
            if (_byKey is not null && _byKey.TryGetValue(key, out rank)) return true;
            rank = -1;
            return false;
        }

        /// <summary>「排最后」查询：键不在声明表 ⇒ <see cref="int.MaxValue"/>（稳定排序下等同于保持枚举序）。</summary>
        /// <param name="key">卡键（<c>SurfaceAmbient.IdOf</c> 的冻结名）。</param>
        internal int RankOrLast(string key)
            => _byKey is not null && _byKey.TryGetValue(key, out var rank) ? rank : int.MaxValue;
    }
}
