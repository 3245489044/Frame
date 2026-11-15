#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Solving;

/// <summary>单节点结算状态。</summary>
public enum SolveStatus
{
    /// <summary>已结算。</summary>
    Computed,

    /// <summary>父区/基准暂不可用 → 保持待算，下一趟重试（不是缺陷）。</summary>
    RetryLater,

    /// <summary>基准契约拒绝（固定像素缺真实 DPI / root 用了声明值兜底）→ 保持待算。</summary>
    BasisRejected,

    /// <summary>原生接管（dock 非 Fill / anchor）→ 不由内核结算。</summary>
    NativeHandled
}

public readonly record struct LayoutSolveResult(SolveStatus Status, LayoutBox Box)
{
    public static LayoutSolveResult Retry() => new(SolveStatus.RetryLater, default);
    public static LayoutSolveResult Rejected() => new(SolveStatus.BasisRejected, default);
    public static LayoutSolveResult Native() => new(SolveStatus.NativeHandled, default);
}

/// <summary>
/// 单节点布局结算（比例 / 固定像素 / dock=Fill）：只产出父相对→全局的矩形，不写任何状态。
/// <para>分割面板不在此分支：其几何由 <see cref="Policies.SplitterGeometryPolicy"/> 计算，宿主适配层负责组装。</para>
/// <para>与 FED 现役实现的差异只在"写回"外置；公式、分支顺序、取整与内在高居中都逐值保持。</para>
/// </summary>
public static class LayoutSolver
{
    public static LayoutSolveResult Solve(
        in LayoutInputs inputs,
        bool hasAllocation,
        in LayoutAllocation allocation,
        long generation,
        bool enforceContracts = true)
    {
        var c = inputs.Constraints;
        var parent = inputs.ParentContentBox;

        if (c.NativeHandled)
            return LayoutSolveResult.Native();

        if (parent.Width <= 0 || parent.Height <= 0)
            return LayoutSolveResult.Retry();

        if (c.IsFixedPixels)
            return SolveFixed(inputs, generation, enforceContracts);

        if (c.Dock == DockMode.Fill)
        {
            return new LayoutSolveResult(SolveStatus.Computed, new LayoutBox(
                parent.X, parent.Y, parent.Width, parent.Height,
                parent.Width, parent.Height, generation));
        }

        int boxLeft;
        int boxTop;
        int boxWidth;
        int boxHeight;

        // 「比例 + 最小像素」双约束：有分配记录时优先采用（含最小宽下界与超额回收结果）。
        // 分配与定位必须同一父矩形：父宽不符 = 按旧父矩形算的旧几何，不得采用也不得退回比例公式
        // （退回公式会以旧父宽盖章，重演「拖拽/嵌套分栏被回滚」）；保持待算，等本趟重建分配。
        if (hasAllocation)
        {
            if (allocation.ParentWidth != parent.Width || allocation.ParentHeight != parent.Height)
                return LayoutSolveResult.Retry();

            boxLeft = allocation.Left;
            boxTop = allocation.Top;
            boxWidth = allocation.Width;
            boxHeight = allocation.Height;
        }
        else
        {
            boxLeft = (int)(c.Left * parent.Width);
            boxTop = (int)(c.Top * parent.Height);
            boxWidth = (int)(c.Width * parent.Width);
            boxHeight = (int)(c.Height * parent.Height);

            // 声明的 minWidth 是外框下界：没有可用分配记录时也必须成立，否则「比例是唯一真值」
            // 会把按钮压到不足一个字符宽而逐字折行（D1–D4 的直接机制）。
            // 上限取父内容宽：父装不下时不制造越界矩形，亏空由 Layout_MinWidth_Overflow/带宽账承载。
            if (c.MinWidthDip > 0 && inputs.DeviceDpi > 0)
            {
                int minWidthPx = DipScale.ToPixels(c.MinWidthDip, inputs.DeviceDpi);
                boxWidth = Math.Max(boxWidth, Math.Min(minWidthPx, parent.Width));
            }
        }

        // 叶节点固有高度（固定高控件不服从分配高）：以固有高为外框高，并在声明盒内垂直居中。
        if (inputs.IntrinsicHeightPx > 0 && inputs.IntrinsicHeightPx < boxHeight)
        {
            boxTop += (boxHeight - inputs.IntrinsicHeightPx) / 2;
            boxHeight = inputs.IntrinsicHeightPx;
        }

        return new LayoutSolveResult(SolveStatus.Computed, new LayoutBox(
            parent.X + boxLeft,
            parent.Y + boxTop,
            boxWidth,
            boxHeight,
            parent.Width,
            parent.Height,
            generation));
    }

    private static LayoutSolveResult SolveFixed(in LayoutInputs inputs, long generation, bool enforceContracts)
    {
        var c = inputs.Constraints;
        var parent = inputs.ParentContentBox;

        int dpi = inputs.DeviceDpi;
        if (dpi <= 0)
        {
            // DIP→像素的分母必须是真实设备 DPI（句柄建好后才可读）；生产入口拒绝换算并保持待算。
            if (enforceContracts)
                return LayoutSolveResult.Rejected();

            dpi = DipScale.ReferenceDpi;
        }

        int ToPixels(int value) => c.FixedIsPixelUnit ? value : DipScale.ToPixels(value, dpi);

        return new LayoutSolveResult(SolveStatus.Computed, new LayoutBox(
            parent.X + ToPixels(c.PixelLeft),
            parent.Y + ToPixels(c.PixelTop),
            ToPixels(c.PixelWidth),
            ToPixels(c.PixelHeight),
            parent.Width,
            parent.Height,
            generation));
    }
}
