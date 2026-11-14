#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using ECS.Components;
using ECS.Core;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.Protocol;
using FrontEndDriven.Shared.Utils;
using TConfig.ECS.Components;
using KernelDipScale = Modules.Frameworks.LayoutKernel.Geometry.DipScale;
using KernelSplitterAxis = Modules.Frameworks.LayoutKernel.Abstractions.SplitterAxis;
using KernelSplitterContentFitPolicy = Modules.Frameworks.LayoutKernel.Policies.SplitterContentFitPolicy;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 分割面板内容最小宽校验结论（结论 + 全部参与数值，可直接消费/断言，不是日志副产品）。
/// <para>数值均为物理 px；<see cref="Verdict"/> 为稳定字符串常量，供门禁/审计按值匹配。</para>
/// </summary>
public readonly struct SplitterContentFit
{
    public SplitterContentFit(
        bool determined, bool fits, int splitterPx, int barPx, double ratio,
        int firstPanelPx, int secondPanelPx,
        int firstMinContentPx, int secondMinContentPx,
        int deficitPx, string verdict)
    {
        Determined = determined;
        Fits = fits;
        SplitterPx = splitterPx;
        BarPx = barPx;
        Ratio = ratio;
        FirstPanelPx = firstPanelPx;
        SecondPanelPx = secondPanelPx;
        FirstMinContentPx = firstMinContentPx;
        SecondMinContentPx = secondMinContentPx;
        DeficitPx = deficitPx;
        Verdict = verdict;
    }

    /// <summary>是否有可判定的内容最小宽（无任何 MinWidth 声明时为 false，不得伪报「装得下」）。</summary>
    public bool Determined { get; }

    /// <summary>已判定且两侧都装得下。</summary>
    public bool Fits { get; }

    /// <summary>分割容器沿分割轴的物理尺寸。</summary>
    public int SplitterPx { get; }

    /// <summary>分割条宽度（物理 px）。</summary>
    public int BarPx { get; }

    /// <summary>当前比例。</summary>
    public double Ratio { get; }

    public int FirstPanelPx { get; }

    public int SecondPanelPx { get; }

    public int FirstMinContentPx { get; }

    public int SecondMinContentPx { get; }

    /// <summary>两侧亏空之和（0 = 装得下）。</summary>
    public int DeficitPx { get; }

    /// <summary>结论：fits / first-underflow / second-underflow / both-underflow / undetermined。</summary>
    public string Verdict { get; }

    public override string ToString()
        => $"{Verdict}:splitter={SplitterPx},ratio={Ratio:F4},bar={BarPx},"
           + $"p1={FirstPanelPx}/{FirstMinContentPx},p2={SecondPanelPx}/{SecondMinContentPx},deficit={DeficitPx}";
}

/// <summary>
/// 分割面板内容最小宽判定（纯函数，任意分割面板/任意方向可复用）。
/// <para>比例本身合法（落在 [0.15,0.85] 等区间）不等于可用：本策略回答的是
/// 「按当前比例切出来的两个面板，是否还装得下各自内容的最小宽」。</para>
/// <para>面板边界只经 <see cref="SplitterMath.PanelRect"/> 结算，与布局几何同一真源。</para>
/// </summary>
public static class SplitterContentFitPolicy
{
    public const string VerdictFits = KernelSplitterContentFitPolicy.VerdictFits;
    public const string VerdictFirstUnderflow = KernelSplitterContentFitPolicy.VerdictFirstUnderflow;
    public const string VerdictSecondUnderflow = KernelSplitterContentFitPolicy.VerdictSecondUnderflow;
    public const string VerdictBothUnderflow = KernelSplitterContentFitPolicy.VerdictBothUnderflow;
    public const string VerdictUndetermined = KernelSplitterContentFitPolicy.VerdictUndetermined;

    public static SplitterContentFit Evaluate(
        Orientation orientation,
        int width, int height, int barPx, double ratio,
        int firstMinContentPx, int secondMinContentPx)
    {
        // 判定逻辑只在内核一份；本方法只做 WinForms Orientation ↔ 内核方向映射与结论回填。
        var fit = KernelSplitterContentFitPolicy.Evaluate(
            orientation == Orientation.Vertical ? KernelSplitterAxis.Vertical : KernelSplitterAxis.Horizontal,
            width, height, barPx, ratio, firstMinContentPx, secondMinContentPx);

        return new SplitterContentFit(
            fit.Determined,
            fit.Fits,
            fit.SplitterPx,
            fit.BarPx,
            fit.Ratio,
            fit.FirstPanelPx,
            fit.SecondPanelPx,
            fit.FirstMinContentPx,
            fit.SecondMinContentPx,
            fit.DeficitPx,
            fit.Verdict);
    }

    /// <summary>内容最小宽可行比例的夹取（内核算法单源；本方法只转发，不另写一套）。</summary>
    public static bool TryFitRatio(
        int splitterPx, int barPx, double ratio,
        int firstMinContentPx, int secondMinContentPx, out double fitted)
        => KernelSplitterContentFitPolicy.TryFitRatio(
            splitterPx, barPx, ratio, firstMinContentPx, secondMinContentPx, out fitted);
}

/// <summary>
/// 分割面板内容最小宽校验的 ECS 适配：从已结算几何 + 子树声明最小宽得出
/// <see cref="SplitterContentFit"/>（结论与数值），供布局系统落成组件/日志。
/// <para>内容最小宽 = 子树内「比例 + 最小像素」行带不溢出所需的最小父宽（<see cref="ProportionalLayoutPolicy.MinimumParentWidth"/>）；
/// 嵌套分割容器按「两个面板各自最小宽 + 栏宽」累加。</para>
/// </summary>
internal static class SplitterContentFitProbe
{
    private const int MaxDepth = 16;

    internal static bool TryEvaluate(
        EntityManager entityManager,
        LayoutCandidateIndex index,
        Entity splitterEntity,
        int dpi,
        out SplitterContentFit fit)
    {
        fit = default;

        if (!entityManager.TryGetComponent<ComputedLayoutComponent>(splitterEntity, out var layout))
            return false;
        if (!entityManager.TryGetComponent<SplitterRatioComponent>(splitterEntity, out var ratio))
            return false;
        if (layout.Width <= 0 || layout.Height <= 0)
            return false;

        int firstMin = 0;
        int secondMin = 0;
        bool anyPanel = false;
        string? configuredOrientation = null;

        foreach (var child in index.ChildrenOf(splitterEntity))
        {
            if (!entityManager.TryGetComponent<SplitterPanelComponent>(child, out var panel))
                continue;

            anyPanel = true;
            configuredOrientation ??= panel.Orientation;

            int min = MeasureContentWidth(entityManager, index, child, dpi, 1);
            if (string.Equals(panel.PanelSide, UIProtocol.SplitterPanel1, StringComparison.OrdinalIgnoreCase))
                firstMin = Math.Max(firstMin, min);
            else
                secondMin = Math.Max(secondMin, min);
        }

        if (!anyPanel)
            return false;

        var orientation = SplitterLayoutSolver.ResolveOrientation(entityManager, splitterEntity, configuredOrientation);
        int bar = SplitterLayoutSolver.ResolveBarWidth(entityManager, splitterEntity);

        fit = SplitterContentFitPolicy.Evaluate(
            orientation, layout.Width, layout.Height, bar, ratio.Ratio, firstMin, secondMin);

        return true;
    }

    /// <summary>容器子树的最小宽（物理 px）；无最小宽声明返回 0。</summary>
    private static int MeasureContentWidth(
        EntityManager entityManager, LayoutCandidateIndex index, Entity container, int dpi, int depth)
    {
        if (depth > MaxDepth)
            return 0;

        // 嵌套分割容器：两个面板各自的最小宽必须并排装下（+ 栏宽）。
        if (entityManager.TryGetComponent<SplitterRatioComponent>(container, out _))
            return MeasureSplitContainer(entityManager, index, container, dpi, depth);

        var slots = new List<ProportionalLayoutPolicy.Slot>();
        foreach (var child in index.ChildrenOf(container))
        {
            if (!entityManager.TryGetComponent<ProportionalLayoutComponent>(child, out var prop))
                continue;
            if (LayoutQuery.IsNativeIntent(entityManager, child))
                continue;
            if (entityManager.HasComponent<SplitterPanelComponent>(child))
                continue;

            // minWidth 是外框下界（P2 契约同口径）：只做 DIP→px，不叠加内容内衬。
            int ownMinPx = ProportionalLayoutPolicy.ScaleDip(prop.MinWidthDip, dpi);
            int intrinsicPx = MeasureContentWidth(entityManager, index, child, dpi, depth + 1);
            int minPx = Math.Max(ownMinPx, intrinsicPx);

            slots.Add(new ProportionalLayoutPolicy.Slot(
                child,
                prop.Left,
                prop.Top,
                prop.Width,
                prop.Height,
                KernelDipScale.ToDip(minPx, dpi),
                prop.MinHeightDip,
                prop.ShrinkPriority));
        }

        if (slots.Count == 0)
            return 0;

        int height = entityManager.TryGetComponent<ComputedLayoutComponent>(container, out var layout) && layout.Height > 0
            ? layout.Height
            : 1;

        return ProportionalLayoutPolicy.MinimumParentWidth(height, dpi, slots);
    }

    private static int MeasureSplitContainer(
        EntityManager entityManager, LayoutCandidateIndex index, Entity splitterEntity, int dpi, int depth)
    {
        int first = 0;
        int second = 0;

        foreach (var child in index.ChildrenOf(splitterEntity))
        {
            if (!entityManager.TryGetComponent<SplitterPanelComponent>(child, out var panel))
                continue;

            int min = MeasureContentWidth(entityManager, index, child, dpi, depth + 1);
            if (string.Equals(panel.PanelSide, UIProtocol.SplitterPanel1, StringComparison.OrdinalIgnoreCase))
                first = Math.Max(first, min);
            else
                second = Math.Max(second, min);
        }

        int bar = SplitterLayoutSolver.ResolveBarWidth(entityManager, splitterEntity);
        return first + second + bar;
    }
}
