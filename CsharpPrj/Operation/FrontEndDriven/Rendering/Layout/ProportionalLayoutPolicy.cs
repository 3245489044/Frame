#nullable enable

using System;
using System.Collections.Generic;
using ECS.Core;
using KernelArrangeInput = Modules.Frameworks.LayoutKernel.Policies.ArrangeInput;
using KernelArrangePolicy = Modules.Frameworks.LayoutKernel.Policies.ArrangePolicy;
using KernelArrangeRule = Modules.Frameworks.LayoutKernel.Policies.ArrangeRule;
using KernelDipScale = Modules.Frameworks.LayoutKernel.Geometry.DipScale;
using KernelNodeId = Modules.Frameworks.LayoutKernel.Abstractions.LayoutNodeId;
using KernelPolicy = Modules.Frameworks.LayoutKernel.Policies.ProportionalBandPolicy;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 「比例 + 最小像素」双约束分配策略（FED 适配层）。
/// <para>算法唯一实现在 <see cref="KernelPolicy"/>（Modules.Frameworks.LayoutKernel）；
/// 本类只做 <see cref="Entity"/> ↔ 内核节点标识的映射与结果回填，禁止在此复制排布/回收公式。</para>
/// </summary>
public static class ProportionalLayoutPolicy
{
    /// <summary>DIP 参考 DPI（配置里的 minWidth/minHeight 以 96 dpi 为基准）。</summary>
    public const int ReferenceDpi = KernelDipScale.ReferenceDpi;

    public const string EffectiveRatio = KernelPolicy.EffectiveRatio;
    public const string EffectiveMin = KernelPolicy.EffectiveMin;
    public const string EffectiveShrunk = KernelPolicy.EffectiveShrunk;
    public const string EffectiveOverflow = KernelPolicy.EffectiveOverflow;

    /// <summary>DIP → 物理像素（按实际 DeviceDpi 折算，不写死像素）。</summary>
    public static int ScaleDip(int dip, int dpi) => KernelDipScale.ToPixels(dip, dpi);

    /// <summary>名义比例尺寸（沿用既有取整语义，保证无最小约束时逐值不变）。</summary>
    public static int Nominal(float ratio, int extent) => KernelPolicy.Nominal(ratio, extent);

    public readonly struct Slot
    {
        /// <summary>兼容构造：回收与富余吸收沿用同一权重（旧语义，逐值不变）。</summary>
        public Slot(
            Entity entity,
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

        /// <summary>双权重构造：<paramref name="shrinkWeight"/> 只管回收顺序，<paramref name="growWeight"/> 只管富余吸收。</summary>
        public Slot(
            Entity entity,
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

        public Entity Entity { get; }
        public float Left { get; }
        public float Top { get; }
        public float Width { get; }
        public float Height { get; }
        public int MinWidthDip { get; }
        public int MinHeightDip { get; }

        /// <summary>超额回收权重：0 = 刚性；&gt;0 数值越大越先让出。</summary>
        public int ShrinkWeight { get; }

        /// <summary>富余吸收权重：0 = 不吸收；&gt;0 数值最小者吸收全部富余。</summary>
        public int GrowWeight { get; }
    }

    public readonly struct Result
    {
        public Result(
            Entity entity,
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

        public Entity Entity { get; }
        public int Left { get; }
        public int Top { get; }
        public int Width { get; }
        public int Height { get; }
        public int NominalWidth { get; }
        public int MinWidthPx { get; }

        /// <summary>成员自身生效约束：ratio | min | shrunk；仅当自身低于最小像素下界时为 overflow。</summary>
        public string Effective { get; }

        /// <summary>成员自身亏空 = max(0, 最小物理宽 − 分配宽)；带级亏空见 <see cref="BandResult.OverflowPx"/>。</summary>
        public int OverflowPx { get; }
    }

    /// <summary>行带级分配结果：成员明细 + 该带的不可回收亏空（band-level 单一真源）。</summary>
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

        /// <summary>行带序号（同一父容器内按 top/left 排序后的 0 基序号）。</summary>
        public int Index { get; }

        /// <summary>行带顶边（物理 px，父相对）。</summary>
        public int Top { get; }

        /// <summary>行带底边（物理 px，父相对）。</summary>
        public int Bottom { get; }

        /// <summary>行带高度（物理 px）。</summary>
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

    /// <summary>对同一父容器的比例子实体做双约束分配；返回每个实体的父相对矩形与生效约束记录（按带顺序摊平）。</summary>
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

    /// <summary>带级分配（溢出判定的唯一入口）：返回每个行带的成员明细与带级亏空。</summary>
    public static IReadOnlyList<BandResult> AllocateBands(
        int parentWidth,
        int parentHeight,
        int dpi,
        IReadOnlyList<Slot> slots)
    {
        if (slots.Count == 0)
            return Array.Empty<BandResult>();

        var entities = new KernelNodeId[slots.Count];
        var kernelSlots = new KernelPolicy.Slot[slots.Count];
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var nodeId = new KernelNodeId(slot.Entity.Id, slot.Entity.Version);
            entities[i] = nodeId;
            kernelSlots[i] = new KernelPolicy.Slot(
                nodeId,
                slot.Left, slot.Top, slot.Width, slot.Height,
                slot.MinWidthDip, slot.MinHeightDip, slot.ShrinkWeight, slot.GrowWeight);
        }

        // 内核结果按节点标识回填 Entity：映射表只建一次，避免逐结果线性查找。
        var lookup = new Dictionary<KernelNodeId, Entity>(slots.Count);
        for (int i = 0; i < slots.Count; i++)
            lookup[entities[i]] = slots[i].Entity;

        // Canvas 只是排布唯一入口 Arrange(rule) 的一个分支（LY2 单一入口）：
        // 入口内部委托 AllocateBands，输入/输出原样传递 ⇒ 与迁移前逐值一致。
        var arranged = KernelArrangePolicy.Arrange(
            KernelArrangeRule.Canvas(),
            KernelArrangeInput.ForCanvas(parentWidth, parentHeight, dpi, kernelSlots));
        var kernelBands = arranged.Bands;
        if (kernelBands.Count == 0)
            return Array.Empty<BandResult>();

        var bands = new List<BandResult>(kernelBands.Count);
        foreach (var band in kernelBands)
        {
            var members = new Result[band.Members.Count];
            for (int i = 0; i < members.Length; i++)
                members[i] = ToFed(band.Members[i], lookup);

            IReadOnlyList<Result> sacrificed = Array.Empty<Result>();
            if (band.SacrificedMembers.Count > 0)
            {
                var list = new Result[band.SacrificedMembers.Count];
                for (int i = 0; i < list.Length; i++)
                    list[i] = ToFed(band.SacrificedMembers[i], lookup);
                sacrificed = list;
            }

            bands.Add(new BandResult(
                band.Index, band.Top, band.Bottom, band.ParentWidth,
                band.OverflowPx, band.HeightOverflowPx, sacrificed, members));
        }

        return bands;
    }

    /// <summary>反解「该组槽位在同一父高下不产生任何行带亏空」所需的最小父宽（物理 px）。</summary>
    public static int MinimumParentWidth(int parentHeight, int dpi, IReadOnlyList<Slot> slots, int upperBound = 65536)
    {
        if (slots.Count == 0)
            return 0;

        var kernelSlots = new KernelPolicy.Slot[slots.Count];
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            kernelSlots[i] = new KernelPolicy.Slot(
                new KernelNodeId(slot.Entity.Id, slot.Entity.Version),
                slot.Left, slot.Top, slot.Width, slot.Height,
                slot.MinWidthDip, slot.MinHeightDip, slot.ShrinkWeight, slot.GrowWeight);
        }

        return KernelPolicy.MinimumParentWidth(parentHeight, dpi, kernelSlots, upperBound);
    }

    private static Result ToFed(KernelPolicy.Result source, Dictionary<KernelNodeId, Entity> lookup)
    {
        var entity = lookup.TryGetValue(new KernelNodeId(source.Entity.Id, source.Entity.Version), out var found)
            ? found
            : default;

        return new Result(
            entity,
            source.Left,
            source.Top,
            source.Width,
            source.Height,
            source.NominalWidth,
            source.MinWidthPx,
            source.Effective,
            source.OverflowPx);
    }
}
