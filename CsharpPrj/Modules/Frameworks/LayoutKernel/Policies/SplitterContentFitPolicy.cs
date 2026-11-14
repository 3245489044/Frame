#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Abstractions;

namespace Modules.Frameworks.LayoutKernel.Policies;

/// <summary>
/// 分割面板内容最小宽结论（结论 + 全部参与数值，可直接消费/断言，不是日志副产品）。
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

    /// <summary>是否有可判定的内容最小宽（无任何 MinWidth 声明时为 false，不得伪报"装得下"）。</summary>
    public bool Determined { get; }

    /// <summary>已判定且两侧都装得下。</summary>
    public bool Fits { get; }

    /// <summary>分割容器沿分割轴的物理尺寸。</summary>
    public int SplitterPx { get; }

    /// <summary>分割条宽度（物理 px）。</summary>
    public int BarPx { get; }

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
/// <para>比例本身合法（落在 [0,1]）不等于可用：本策略回答"按当前比例切出的两个面板是否还装得下各自内容的最小宽"。</para>
/// <para>面板边界只经 <see cref="SplitterGeometryPolicy.PanelRect"/> 结算，与布局几何同一真源。</para>
/// </summary>
public static class SplitterContentFitPolicy
{
    public const string VerdictFits = "fits";
    public const string VerdictFirstUnderflow = "first-underflow";
    public const string VerdictSecondUnderflow = "second-underflow";
    public const string VerdictBothUnderflow = "both-underflow";
    public const string VerdictUndetermined = "undetermined";

    public static SplitterContentFit Evaluate(
        SplitterAxis axis,
        int width, int height, int barPx, double ratio,
        int firstMinContentPx, int secondMinContentPx)
    {
        var first = SplitterGeometryPolicy.PanelRect(true, ratio, axis, width, height, barPx);
        var second = SplitterGeometryPolicy.PanelRect(false, ratio, axis, width, height, barPx);

        int firstPx = axis == SplitterAxis.Vertical ? first.Width : first.Height;
        int secondPx = axis == SplitterAxis.Vertical ? second.Width : second.Height;
        int splitterPx = axis == SplitterAxis.Vertical ? width : height;

        int firstMin = Math.Max(0, firstMinContentPx);
        int secondMin = Math.Max(0, secondMinContentPx);

        bool firstShort = firstMin > 0 && firstPx < firstMin;
        bool secondShort = secondMin > 0 && secondPx < secondMin;
        bool determined = firstMin > 0 || secondMin > 0;

        int deficit = Math.Max(0, firstMin - firstPx) + Math.Max(0, secondMin - secondPx);

        string verdict = !determined
            ? VerdictUndetermined
            : firstShort && secondShort
                ? VerdictBothUnderflow
                : firstShort
                    ? VerdictFirstUnderflow
                    : secondShort
                        ? VerdictSecondUnderflow
                        : VerdictFits;

        return new SplitterContentFit(
            determined,
            determined && deficit == 0,
            splitterPx,
            Math.Max(0, barPx),
            ratio,
            firstPx,
            secondPx,
            firstMin,
            secondMin,
            deficit,
            verdict);
    }

    /// <summary>
    /// 求「两侧内容最小宽都装得下」的最近合法比例（把结论变成后果的唯一算法）。
    /// <para>返回 false = 物理不可满足（firstMin + secondMin &gt; 可用宽）或尺寸非法，此时 <paramref name="fitted"/> 原样返回，
    /// 调用方不得用夹取掩盖不可满足；调用方应与当前比例比较后再决定是否写回。</para>
    /// <para>可行域 lo=firstMin/dimension、hi=(available−secondMin)/dimension；dist=round(ratio×dimension)，
    /// 边界值经 round 仍恰好等于所需像素，不会因取整再触发一次亏空。</para>
    /// </summary>
    public static bool TryFitRatio(
        int splitterPx, int barPx, double ratio,
        int firstMinContentPx, int secondMinContentPx, out double fitted)
    {
        fitted = ratio;

        int dimension = splitterPx;
        int available = dimension - Math.Max(0, barPx);
        int firstMin = Math.Max(0, firstMinContentPx);
        int secondMin = Math.Max(0, secondMinContentPx);
        if (dimension <= 0 || available <= 0 || firstMin + secondMin > available)
            return false;

        double lo = (double)firstMin / dimension;
        double hi = (double)(available - secondMin) / dimension;
        fitted = Math.Min(Math.Max(ratio, lo), hi);
        return true;
    }
}
