#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Policies;

/// <summary>排布主轴方向（LY2）：Vertical = 项自上而下，Horizontal = 项自左向右。</summary>
public enum StackAxis
{
    Vertical,
    Horizontal,
}

/// <summary>交叉轴对齐（LY2）：同轨元素共享起点 / 中心线 / 终点，或撑满交叉轴。</summary>
public enum StackAlign
{
    Start,
    Center,
    End,

    /// <summary>撑满交叉轴（忽略该轴的比例与最小/最大约束）。</summary>
    Stretch,
}

/// <summary>主轴富余的落位（LY2）：仅当无 GrowWeight 吸收者时生效。</summary>
public enum StackJustify
{
    Start,
    Center,
    End,
}

/// <summary>排布规则（LY2，父声明）：主轴、间距（已由 LY4 解析成 px）、对齐与富余落位。</summary>
public readonly struct StackRule
{
    public StackRule(StackAxis axis, int gapPx, StackAlign align, StackJustify justify)
    {
        Axis = axis;
        GapPx = gapPx < 0 ? 0 : gapPx;
        Align = align;
        Justify = justify;
    }

    /// <summary>主轴方向。</summary>
    public StackAxis Axis { get; }

    /// <summary>相邻项间距（物理 px，已由 LY4 解析）。</summary>
    public int GapPx { get; }

    /// <summary>交叉轴默认对齐（项可经 <see cref="StackItem.SelfAlign"/> 覆盖）。</summary>
    public StackAlign Align { get; }

    /// <summary>主轴富余落位（仅在无 GrowWeight 吸收者时生效）。</summary>
    public StackJustify Justify { get; }
}

/// <summary>单个子项的约束（LY2 子只声明项约束）：主轴 / 交叉轴各一条 LY1 约束。</summary>
public readonly struct StackItem
{
    public StackItem(LayoutNodeId entity, in AxisConstraint main, in AxisConstraint cross, StackAlign? selfAlign = null)
    {
        Entity = entity;
        Main = main;
        Cross = cross;
        SelfAlign = selfAlign;
    }

    public LayoutNodeId Entity { get; }

    /// <summary>主轴约束（高：纵向 / 宽：横向）。</summary>
    public AxisConstraint Main { get; }

    /// <summary>交叉轴约束（宽：纵向 / 高：横向）。</summary>
    public AxisConstraint Cross { get; }

    /// <summary>项级对齐覆盖；null = 用规则默认。</summary>
    public StackAlign? SelfAlign { get; }
}

/// <summary>单项排布结果（父相对矩形，物理 px）。</summary>
public readonly struct StackBox
{
    public StackBox(LayoutNodeId entity, int left, int top, int width, int height)
    {
        Entity = entity;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    public LayoutNodeId Entity { get; }
    public int Left { get; }
    public int Top { get; }
    public int Width { get; }
    public int Height { get; }
}

/// <summary>Stack 排布结果：项矩形 + 主轴总亏空（0 = 父内容框可容纳）。</summary>
public readonly struct StackArrangeResult
{
    public StackArrangeResult(IReadOnlyList<StackBox> boxes, int overflowPx)
    {
        Boxes = boxes;
        OverflowPx = overflowPx;
    }

    public IReadOnlyList<StackBox> Boxes { get; }

    /// <summary>主轴总亏空（物理 px）：MIG-2 只记账，动作由 LY3 溢出层决定。</summary>
    public int OverflowPx { get; }
}

/// <summary>
/// 排布层（LY2）<c>Stack</c> 的唯一实现：父内容框 + 规则 + 项约束 → 项矩形。
/// <para>求解顺序固定（与 §4.3 一致）：项主轴尺寸经 LY1 代数求解 → GrowWeight 归一化吸收富余
/// （无吸收者则按 Justify 落位）→ 交叉轴给尺寸并按 Align 落位 → 整数取整只在代数内发生一次。</para>
/// <para>本策略不做溢出动作（不压缩、不换行、不裁剪）：超出只经 <see cref="StackArrangeResult.OverflowPx"/> 记账，
/// 动作归 LY3；因此 Canvas 路径与存量配置完全不受影响。</para>
/// </summary>
public static class StackPolicy
{
    public static StackArrangeResult Arrange(
        in StackRule rule,
        int contentWidth,
        int contentHeight,
        int dpi,
        IReadOnlyList<StackItem> items)
    {
        if (items.Count == 0 || contentWidth <= 0 || contentHeight <= 0)
            return new StackArrangeResult(Array.Empty<StackBox>(), 0);

        bool vertical = rule.Axis == StackAxis.Vertical;
        int mainExtent = vertical ? contentHeight : contentWidth;
        int crossExtent = vertical ? contentWidth : contentHeight;

        int count = items.Count;
        var mainSize = new int[count];
        var mainMax = new int[count];
        var crossSize = new int[count];
        long sumMain = 0;
        int totalGrow = 0;

        for (int i = 0; i < count; i++)
        {
            var item = items[i];
            mainSize[i] = ResolveAxis(item.Main, mainExtent, dpi, out mainMax[i]);
            crossSize[i] = ResolveAxis(item.Cross, crossExtent, dpi, out _);
            sumMain += mainSize[i];
            totalGrow += Math.Max(0, item.Main.GrowWeight);
        }

        long gapTotal = (long)rule.GapPx * (count - 1);
        long slack = mainExtent - gapTotal - sumMain;
        int offset = 0;

        if (slack > 0)
        {
            if (totalGrow > 0)
                Grow(mainSize, mainMax, items, slack, totalGrow);
            else
                offset = rule.Justify switch
                {
                    StackJustify.Center => (int)(slack / 2),
                    StackJustify.End => (int)slack,
                    _ => 0,
                };
        }

        int overflowPx = slack < 0 ? (int)(-slack) : 0;
        var boxes = new StackBox[count];
        int cursor = offset;

        for (int i = 0; i < count; i++)
        {
            var item = items[i];
            int mainPosition = cursor;
            cursor += mainSize[i] + rule.GapPx;

            var align = item.SelfAlign ?? rule.Align;
            // 交叉轴下界同样是硬约束：不夹到父内容框（超界由 LY3 记账/动作，Stack 不静默压缩）。
            int cross = align == StackAlign.Stretch ? crossExtent : crossSize[i];

            int crossPosition = align switch
            {
                StackAlign.Center => (crossExtent - cross) / 2,
                StackAlign.End => crossExtent - cross,
                _ => 0,
            };

            boxes[i] = vertical
                ? new StackBox(item.Entity, crossPosition, mainPosition, cross, mainSize[i])
                : new StackBox(item.Entity, mainPosition, crossPosition, mainSize[i], cross);
        }

        return new StackArrangeResult(boxes, overflowPx);
    }

    /// <summary>单轴尺寸：LY1 代数求解（比例/固定 → 下界钳制 → 上界钳制），取整只发生在代数内。</summary>
    private static int ResolveAxis(in AxisConstraint constraint, int parentExtent, int dpi, out int maxPx)
    {
        int nominal = AxisConstraintPolicy.ResolveNominal(constraint, parentExtent, dpi);
        int minPx = AxisConstraintPolicy.ResolveMin(constraint, dpi);
        maxPx = AxisConstraintPolicy.ResolveMax(constraint, dpi);

        // min 优先于 max：下界是"不得小于"的硬约束，上界只用于"不要更大"。
        if (maxPx < minPx)
            maxPx = minPx;

        return AxisConstraintPolicy.ApplyMaximum(AxisConstraintPolicy.ApplyMinimum(nominal, minPx), maxPx);
    }

    /// <summary>
    /// 富余按 GrowWeight 归一化分配（整数、确定性）：先按权重取整分配，余数按声明序逐项 1 px 补足；
    /// 达到上界后不再接收，剩余富余留在主轴末端（等价 Start）。
    /// </summary>
    private static void Grow(int[] mainSize, int[] mainMax, IReadOnlyList<StackItem> items, long slack, int totalGrow)
    {
        long distributed = 0;
        for (int i = 0; i < mainSize.Length; i++)
        {
            int weight = items[i].Main.GrowWeight;
            if (weight <= 0)
                continue;

            long share = slack * weight / totalGrow;
            int capacity = mainMax[i] - mainSize[i];
            int extra = share > capacity ? capacity : (int)share;
            if (extra <= 0)
                continue;

            mainSize[i] += extra;
            distributed += extra;
        }

        long remainder = slack - distributed;
        while (remainder > 0)
        {
            bool any = false;
            for (int i = 0; i < mainSize.Length && remainder > 0; i++)
            {
                if (items[i].Main.GrowWeight <= 0 || mainSize[i] >= mainMax[i])
                    continue;

                mainSize[i]++;
                remainder--;
                any = true;
            }

            if (!any)
                break;
        }
    }
}
