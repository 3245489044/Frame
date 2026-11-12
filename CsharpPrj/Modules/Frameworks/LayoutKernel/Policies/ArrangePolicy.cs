#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.LayoutKernel.Policies;

/// <summary>排布原语种类（LY2）：同一入口下的互斥分支，不是并列 API。</summary>
public enum ArrangeKind
{
    /// <summary>坐标兼容分支（迁移期）：内部委托 <see cref="ProportionalBandPolicy"/>，逐值不变。</summary>
    Canvas,

    /// <summary>结构化堆叠分支：委托 <see cref="StackPolicy"/>。</summary>
    Stack,
}

/// <summary>排布规则（LY2，父声明）：<see cref="Kind"/> 选择唯一分支，载荷为该分支参数。</summary>
public readonly struct ArrangeRule
{
    private ArrangeRule(ArrangeKind kind, StackRule stack)
    {
        Kind = kind;
        Stack = stack;
    }

    public ArrangeKind Kind { get; }

    /// <summary>仅 <see cref="ArrangeKind.Stack"/> 有效。</summary>
    public StackRule Stack { get; }

    public static ArrangeRule Canvas() => new(ArrangeKind.Canvas, default);

    public static ArrangeRule ForStack(in StackRule rule) => new(ArrangeKind.Stack, rule);
}

/// <summary>
/// 排布输入：父内容框（已扣 LY0 inset）+ 宿主 DPI + 分支载荷。
/// <para>Canvas 载荷是旧坐标槽（迁移期兼容），Stack 载荷是项约束；两者互斥，由 <see cref="ArrangeRule.Kind"/> 选择。</para>
/// </summary>
public readonly struct ArrangeInput
{
    private ArrangeInput(
        int contentWidth,
        int contentHeight,
        int dpi,
        IReadOnlyList<StackItem>? items,
        IReadOnlyList<ProportionalBandPolicy.Slot>? canvasSlots)
    {
        ContentWidth = contentWidth;
        ContentHeight = contentHeight;
        Dpi = dpi;
        Items = items;
        CanvasSlots = canvasSlots;
    }

    /// <summary>父内容框宽（物理 px）。</summary>
    public int ContentWidth { get; }

    /// <summary>父内容框高（物理 px）。</summary>
    public int ContentHeight { get; }

    public int Dpi { get; }

    /// <summary>仅 Stack 分支非空。</summary>
    public IReadOnlyList<StackItem>? Items { get; }

    /// <summary>仅 Canvas 分支非空。</summary>
    public IReadOnlyList<ProportionalBandPolicy.Slot>? CanvasSlots { get; }

    public static ArrangeInput ForStack(
        int contentWidth, int contentHeight, int dpi, IReadOnlyList<StackItem> items)
        => new(contentWidth, contentHeight, dpi, items, null);

    public static ArrangeInput ForCanvas(
        int contentWidth, int contentHeight, int dpi, IReadOnlyList<ProportionalBandPolicy.Slot> slots)
        => new(contentWidth, contentHeight, dpi, null, slots);
}

/// <summary>排布输出：分支载荷 + 溢出（0 = 可容纳；动作归 LY3）。</summary>
public readonly struct ArrangeOutput
{
    public ArrangeOutput(
        ArrangeKind kind,
        IReadOnlyList<StackBox> boxes,
        IReadOnlyList<ProportionalBandPolicy.BandResult> bands,
        int overflowPx)
    {
        Kind = kind;
        Boxes = boxes;
        Bands = bands;
        OverflowPx = overflowPx;
    }

    public ArrangeKind Kind { get; }

    /// <summary>Stack 分支的项矩形；Canvas 分支为空。</summary>
    public IReadOnlyList<StackBox> Boxes { get; }

    /// <summary>Canvas 分支的行带结果（与旧实现同一集合内容）；Stack 分支为空。</summary>
    public IReadOnlyList<ProportionalBandPolicy.BandResult> Bands { get; }

    /// <summary>溢出：Stack = 主轴总亏空；Canvas = 各行带 <c>OverflowPx</c> 之和。</summary>
    public int OverflowPx { get; }
}

/// <summary>
/// 排布唯一入口（LY2）：<c>Kind</c> 是同一条入口下的互斥分支。
/// <para>Canvas 分支内部委托 <see cref="ProportionalBandPolicy.AllocateBands"/>，输入/输出原样传递 ⇒ 逐值不变，
/// 不构成第二套坐标实现；新增原语只在本入口加分支，不得另开并列 API。</para>
/// </summary>
public static class ArrangePolicy
{
    private static readonly StackBox[] NoBoxes = Array.Empty<StackBox>();
    private static readonly ProportionalBandPolicy.BandResult[] NoBands =
        Array.Empty<ProportionalBandPolicy.BandResult>();

    public static ArrangeOutput Arrange(in ArrangeRule rule, in ArrangeInput input)
    {
        switch (rule.Kind)
        {
            case ArrangeKind.Canvas:
            {
                var slots = input.CanvasSlots ?? Array.Empty<ProportionalBandPolicy.Slot>();
                var bands = ProportionalBandPolicy.AllocateBands(
                    input.ContentWidth, input.ContentHeight, input.Dpi, slots);

                int overflowPx = 0;
                for (int i = 0; i < bands.Count; i++)
                    overflowPx += bands[i].OverflowPx;

                return new ArrangeOutput(ArrangeKind.Canvas, NoBoxes, bands, overflowPx);
            }

            case ArrangeKind.Stack:
            {
                var items = input.Items ?? Array.Empty<StackItem>();
                var stacked = StackPolicy.Arrange(
                    rule.Stack, input.ContentWidth, input.ContentHeight, input.Dpi, items);

                return new ArrangeOutput(ArrangeKind.Stack, stacked.Boxes, NoBands, stacked.OverflowPx);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(rule), rule.Kind, "未知排布种类");
        }
    }
}
