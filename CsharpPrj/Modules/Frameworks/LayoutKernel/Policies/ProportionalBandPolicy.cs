#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Policies;

/// <summary>
/// 「比例 + 最小像素」双约束分配策略（纯函数，无 I/O，可单测）：
///   分配宽 = max(round(比例 × 父宽), DIP→px(最小宽))。
/// 超额回收规则：
///   1) 同一父内按垂直重叠划分「行带」；
///   2) 每带按声明左序顺序排布，间隙取名义间隙（名义左边界差 − 名义宽）；
///   3) 带内总宽超出父宽时，只从 ShrinkWeight &gt; 0 的弹性列按权重降序回收，最低到其最小像素宽；
///      刚性列（ShrinkWeight = 0）永不低于下界；富余则交给 GrowWeight 最小的吸收列（两权重相互独立）；
///   4) 回收后仍超出 → 记录 overflow（不换行、不裁字、不侵占相邻带）。
/// </summary>
public static class ProportionalBandPolicy
{
    public const string EffectiveRatio = "ratio";
    public const string EffectiveMin = "min";
    public const string EffectiveShrunk = "shrunk";
    public const string EffectiveOverflow = "overflow";

    /// <summary>名义比例尺寸（截断口径的唯一实现在轴约束代数内，保证无最小约束时逐值不变）。</summary>
    public static int Nominal(float ratio, int extent) => AxisConstraintPolicy.Nominal(ratio, extent);

    public readonly struct Slot
    {
        /// <summary>兼容构造：回收与富余吸收沿用同一优先级（旧语义，逐值不变）。</summary>
        public Slot(
            LayoutNodeId entity,
            float left,
            float top,
            float width,
            float height,
            int minWidthDip,
            int minHeightDip,
            int shrinkWeight)
            : this(entity, left, top, width, height, minWidthDip, minHeightDip, shrinkWeight, shrinkWeight)
        {
        }

        /// <summary>
        /// 双权重构造（约束语义拆分）：<paramref name="shrinkWeight"/> 只决定「超额回收顺序」，
        /// <paramref name="growWeight"/> 只决定「富余吸收者」——两者不再互相绑定。
        /// <para>0 = 该方向不参与（刚性 / 不吸收）；回收按权重降序，吸收取权重最小者（与旧实现逐值一致）。</para>
        /// </summary>
        public Slot(
            LayoutNodeId entity,
            float left,
            float top,
            float width,
            float height,
            int minWidthDip,
            int minHeightDip,
            int shrinkWeight,
            int growWeight)
        {
            Entity = entity;
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            MinWidthDip = minWidthDip;
            MinHeightDip = minHeightDip;
            ShrinkWeight = shrinkWeight;
            GrowWeight = growWeight;
        }

        public LayoutNodeId Entity { get; }
        public float Left { get; }
        public float Top { get; }
        public float Width { get; }
        public float Height { get; }
        public int MinWidthDip { get; }
        public int MinHeightDip { get; }

        /// <summary>超额回收权重：0 = 刚性列（永不低于最小宽）；&gt;0 = 可回收，数值越大越先让出。</summary>
        public int ShrinkWeight { get; }

        /// <summary>富余吸收权重：0 = 不吸收；&gt;0 = 可吸收，数值最小者吸收全部富余（旧语义单吸收器）。</summary>
        public int GrowWeight { get; }
    }

    public readonly struct Result
    {
        public Result(
            LayoutNodeId entity,
            int left,
            int top,
            int width,
            int height,
            int nominalWidth,
            int minWidthPx,
            string effective,
            int overflowPx)
        {
            Entity = entity;
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            NominalWidth = nominalWidth;
            MinWidthPx = minWidthPx;
            Effective = effective;
            OverflowPx = overflowPx;
        }

        public LayoutNodeId Entity { get; }
        public int Left { get; }
        public int Top { get; }
        public int Width { get; }
        public int Height { get; }
        public int NominalWidth { get; }
        public int MinWidthPx { get; }

        /// <summary>成员自身生效约束：ratio | min | shrunk；仅当自身低于最小像素下界时为 overflow。</summary>
        public string Effective { get; }

        /// <summary>成员自身亏空 = max(0, 最小物理宽 − 分配宽)；行带级亏空记在 <see cref="BandResult.OverflowPx"/>。</summary>
        public int OverflowPx { get; }
    }

    /// <summary>行带级分配结果：成员明细 + 该带的不可回收亏空（带级单一真源）。</summary>
    public readonly struct BandResult
    {
        public BandResult(
            int index,
            int top,
            int bottom,
            int parentWidth,
            int overflowPx,
            int heightOverflowPx,
            IReadOnlyList<Result> sacrificedMembers,
            IReadOnlyList<Result> members)
        {
            Index = index;
            Top = top;
            Bottom = bottom;
            ParentWidth = parentWidth;
            OverflowPx = overflowPx;
            HeightOverflowPx = heightOverflowPx;
            SacrificedMembers = sacrificedMembers;
            Members = members;
        }

        /// <summary>行带序号（同一父内按 top/left 排序后的 0 基序号）。</summary>
        public int Index { get; }

        /// <summary>行带顶边（物理 px，父相对）。</summary>
        public int Top { get; }

        /// <summary>行带底边（物理 px，父相对）。</summary>
        public int Bottom { get; }

        public int Height => Bottom - Top;

        /// <summary>父容器宽（物理 px）。</summary>
        public int ParentWidth { get; }

        /// <summary>行带级亏空：回收弹性列后仍超出父宽的像素（0 = 该带可容纳）。</summary>
        public int OverflowPx { get; }

        /// <summary>行带纵向降级量：带底越过父底的像素（0 = 带在父高内）。</summary>
        public int HeightOverflowPx { get; }

        /// <summary>被牺牲成员（仅当 <see cref="HeightOverflowPx"/> &gt; 0 时非空）。</summary>
        public IReadOnlyList<Result> SacrificedMembers { get; }

        /// <summary>带内成员分配结果（顺序 = 排布顺序）。</summary>
        public IReadOnlyList<Result> Members { get; }
    }

    /// <summary>对同一父的比例子节点做双约束分配；返回按带顺序摊平的父相对矩形与生效约束。</summary>
    public static IReadOnlyList<Result> Allocate(
        int parentWidth,
        int parentHeight,
        int dpi,
        IReadOnlyList<Slot> slots)
    {
        var bands = AllocateBands(parentWidth, parentHeight, dpi, slots);
        if (bands.Count == 0)
            return Array.Empty<Result>();

        var results = new List<Result>(slots.Count);
        foreach (var band in bands)
            results.AddRange(band.Members);

        return results;
    }

    /// <summary>带级分配（溢出判定的唯一入口）：每带汇总一条、成员明细内附。</summary>
    public static IReadOnlyList<BandResult> AllocateBands(
        int parentWidth,
        int parentHeight,
        int dpi,
        IReadOnlyList<Slot> slots)
    {
        if (slots.Count == 0 || parentWidth <= 0 || parentHeight <= 0)
            return Array.Empty<BandResult>();

        int count = slots.Count;
        var nominalLeft = new int[count];
        var nominalTop = new int[count];
        var nominalWidth = new int[count];
        var nominalHeight = new int[count];
        var effectiveHeight = new int[count];
        var minWidthPx = new int[count];
        var minHeightPx = new int[count];
        var widthConstraints = new AxisConstraint[count];

        for (int i = 0; i < count; i++)
        {
            var slot = slots[i];
            // 尺寸求解全部下沉到轴约束代数（LY1）：此处不再出现乘法/取整/钳制。
            var widthAxis = AxisConstraint.FromRatio(slot.Width, slot.MinWidthDip, slot.ShrinkWeight, slot.GrowWeight);
            var heightAxis = AxisConstraint.FromRatio(slot.Height, slot.MinHeightDip, slot.ShrinkWeight, slot.GrowWeight);
            widthConstraints[i] = widthAxis;

            nominalLeft[i] = Nominal(slot.Left, parentWidth);
            nominalTop[i] = Nominal(slot.Top, parentHeight);
            nominalWidth[i] = AxisConstraintPolicy.ResolveNominal(widthAxis, parentWidth, dpi);
            nominalHeight[i] = AxisConstraintPolicy.ResolveNominal(heightAxis, parentHeight, dpi);
            // min 是外框下界：只做 DIP→px，不再加内容内衬（内衬由宿主的唯一扣减层负责）。
            minWidthPx[i] = AxisConstraintPolicy.ResolveMin(widthAxis, dpi);
            minHeightPx[i] = AxisConstraintPolicy.ResolveMin(heightAxis, dpi);
            // 分带与落位必须同一放大值，否则"分带用名义高、落位用放大高"会让带底越过下一带顶。
            effectiveHeight[i] = AxisConstraintPolicy.ApplyMinimum(nominalHeight[i], minHeightPx[i]);
        }

        var results = new Result[count];
        var assigned = new bool[count];
        var bandResults = new List<BandResult>();

        foreach (var band in BuildBands(nominalTop, effectiveHeight, nominalLeft))
        {
            bandResults.Add(AllocateBand(bandResults.Count, band, slots, widthConstraints, nominalLeft, nominalTop,
                nominalWidth, effectiveHeight, minWidthPx, parentWidth, parentHeight, results, assigned));
        }

        // 防御：未分配的按单槽带兜底（单成员带，无带级亏空）。
        for (int i = 0; i < count; i++)
        {
            if (assigned[i])
                continue;

            int width = Math.Max(nominalWidth[i], minWidthPx[i]);
            var result = new Result(slots[i].Entity,
                nominalLeft[i], nominalTop[i],
                width,
                effectiveHeight[i],
                nominalWidth[i], minWidthPx[i],
                width < minWidthPx[i] ? EffectiveOverflow : EffectiveRatio,
                Math.Max(0, minWidthPx[i] - width));

            results[i] = result;
            int fallbackTop = nominalTop[i];
            int fallbackBottom = fallbackTop + result.Height;
            int fallbackHeightOverflow = Math.Max(0, fallbackBottom - parentHeight);
            bandResults.Add(new BandResult(bandResults.Count,
                fallbackTop, fallbackBottom, parentWidth, 0,
                fallbackHeightOverflow,
                fallbackHeightOverflow > 0 ? new[] { result } : Array.Empty<Result>(),
                new[] { result }));
        }

        return bandResults;
    }

    /// <summary>
    /// 反解「该组槽位在同一父高下不产生任何行带亏空」所需的最小父宽（物理 px）：
    /// 低于该宽度时，即使弹性列全部回收到最小像素宽，仍有成员被裁。
    /// <para>无 MinWidth 声明返回 0；上界仍装不下返回上界（调用方据 deficit 判定不可达）。</para>
    /// <para>只经 <see cref="AllocateBands"/> 二分求解，不复制排布/回收逻辑。</para>
    /// </summary>
    public static int MinimumParentWidth(int parentHeight, int dpi, IReadOnlyList<Slot> slots, int upperBound = 65536)
    {
        if (slots.Count == 0 || parentHeight <= 0)
            return 0;

        bool anyMin = false;
        for (int i = 0; i < slots.Count; i++)
        {
            if (slots[i].MinWidthDip > 0)
            {
                anyMin = true;
                break;
            }
        }

        if (!anyMin)
            return 0;

        int high = Math.Max(1, upperBound);
        if (!Fits(high))
            return high;

        int low = 1;
        if (Fits(low))
            return low;

        while (low + 1 < high)
        {
            int mid = low + (high - low) / 2;
            if (Fits(mid))
                high = mid;
            else
                low = mid;
        }

        return high;

        bool Fits(int width)
        {
            var bands = AllocateBands(width, parentHeight, dpi, slots);
            if (bands.Count == 0)
                return false;

            foreach (var band in bands)
            {
                if (band.OverflowPx > 0)
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// 按垂直重叠聚成行带（交集 &gt; 较矮者高度的一半视为同一带）。
    /// 入参高度必须是成员的最终高度 max(名义高, 最小高)。
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<int>> BuildBands(
        int[] nominalTop, int[] bandHeight, int[] nominalLeft)
    {
        var order = new List<int>(nominalTop.Length);
        for (int i = 0; i < nominalTop.Length; i++)
            order.Add(i);

        order.Sort((a, b) =>
        {
            int cmp = nominalTop[a].CompareTo(nominalTop[b]);
            return cmp != 0 ? cmp : nominalLeft[a].CompareTo(nominalLeft[b]);
        });

        var bands = new List<IReadOnlyList<int>>();
        var current = new List<int>();
        int bandTop = 0;
        int bandBottom = 0;

        foreach (int index in order)
        {
            int top = nominalTop[index];
            int height = Math.Max(0, bandHeight[index]);
            int bottom = top + height;

            bool sameBand = current.Count > 0
                && Math.Min(bandBottom, bottom) - Math.Max(bandTop, top)
                    > Math.Min(bandBottom - bandTop, height) / 2;

            if (!sameBand)
            {
                if (current.Count > 0)
                    bands.Add(current);
                current = new List<int>();
                bandTop = top;
                bandBottom = bottom;
            }
            else
            {
                bandTop = Math.Min(bandTop, top);
                bandBottom = Math.Max(bandBottom, bottom);
            }

            current.Add(index);
        }

        if (current.Count > 0)
            bands.Add(current);

        return bands;
    }

    private static BandResult AllocateBand(
        int bandIndex,
        IReadOnlyList<int> band,
        IReadOnlyList<Slot> slots,
        AxisConstraint[] widthConstraints,
        int[] nominalLeft,
        int[] nominalTop,
        int[] nominalWidth,
        int[] effectiveHeight,
        int[] minWidthPx,
        int parentWidth,
        int parentHeight,
        Result[] results,
        bool[] assigned)
    {
        int count = band.Count;
        var widths = new int[count];
        var effective = new string[count];

        for (int k = 0; k < count; k++)
        {
            int index = band[k];
            widths[k] = AxisConstraintPolicy.ApplyMinimum(nominalWidth[index], minWidthPx[index]);
            effective[k] = widths[k] > nominalWidth[index] ? EffectiveMin : EffectiveRatio;
        }

        // 名义间隙（以名义左边界和名义宽推导，保持设计间距）。
        var gaps = new int[count];
        for (int k = 0; k < count - 1; k++)
        {
            int index = band[k];
            int next = band[k + 1];
            gaps[k] = Math.Max(0, nominalLeft[next] - (nominalLeft[index] + nominalWidth[index]));
        }

        int start = nominalLeft[band[0]];
        long total = start;
        for (int k = 0; k < count; k++)
            total += widths[k] + gaps[k];

        long deficit = total - parentWidth;

        if (deficit > 0)
        {
            // 超额回收：弹性列按优先级降序让出空间，最低到其最小像素宽。
            var elastic = new List<int>();
            for (int k = 0; k < count; k++)
            {
                if (AxisConstraintPolicy.CanShrink(widthConstraints[band[k]]))
                    elastic.Add(k);
            }

            elastic.Sort((a, b) =>
            {
                int cmp = widthConstraints[band[b]].ShrinkWeight.CompareTo(widthConstraints[band[a]].ShrinkWeight);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });

            foreach (int k in elastic)
            {
                if (deficit <= 0)
                    break;

                int floor = minWidthPx[band[k]];
                int reducible = widths[k] - floor;
                if (reducible <= 0)
                    continue;

                int take = (int)Math.Min(deficit, reducible);
                widths[k] -= take;
                deficit -= take;
                effective[k] = EffectiveShrunk;
            }
        }
        else if (deficit < 0)
        {
            // 富余空间交给弹性「吸收器」，使带右缘与父右缘对齐（无吸收器则保持设计间距）。
            // 吸收权重与回收权重相互独立：可让出空间的列不一定吸收富余（SEM1 拆分）。
            int absorber = -1;
            for (int k = 0; k < count; k++)
            {
                if (!AxisConstraintPolicy.CanGrow(widthConstraints[band[k]]))
                    continue;
                if (absorber < 0
                    || widthConstraints[band[k]].GrowWeight < widthConstraints[band[absorber]].GrowWeight)
                    absorber = k;
            }

            if (absorber >= 0)
                widths[absorber] += (int)(-deficit);
        }

        int overflow = deficit > 0 ? (int)deficit : 0;

        // 顺序排布：起点 = 首列名义左边界；其后各列紧接前列 + 名义间隙。
        int cursor = start;
        int bandTop = int.MaxValue;
        int bandBottom = int.MinValue;
        var members = new Result[count];

        for (int k = 0; k < count; k++)
        {
            int index = band[k];
            int left = cursor;
            int height = effectiveHeight[index];
            int memberOverflow = Math.Max(0, minWidthPx[index] - widths[k]);

            members[k] = new Result(
                slots[index].Entity,
                left,
                nominalTop[index],
                widths[k],
                height,
                nominalWidth[index],
                minWidthPx[index],
                // 成员自身生效约束不被带级亏空覆盖：band 亏空只记在 BandResult.OverflowPx。
                memberOverflow > 0 ? EffectiveOverflow : effective[k],
                memberOverflow);

            results[index] = members[k];
            assigned[index] = true;

            bandTop = Math.Min(bandTop, nominalTop[index]);
            bandBottom = Math.Max(bandBottom, nominalTop[index] + height);

            cursor = left + widths[k] + gaps[k];
        }

        // 显式降级：带高按成员最小高放大后若仍越过父底，登记带纵向降级与被牺牲成员（成员高度不截断）。
        int heightOverflow = Math.Max(0, bandBottom - parentHeight);
        IReadOnlyList<Result> sacrificed = Array.Empty<Result>();
        if (heightOverflow > 0)
        {
            var sacrificedList = new List<Result>();
            for (int k = 0; k < count; k++)
            {
                if (members[k].Top + members[k].Height > parentHeight)
                    sacrificedList.Add(members[k]);
            }

            sacrificed = sacrificedList;
        }

        return new BandResult(bandIndex, bandTop, bandBottom, parentWidth, overflow,
            heightOverflow, sacrificed, members);
    }
}
