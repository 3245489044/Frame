#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Abstractions;

namespace Modules.Frameworks.LayoutKernel.Policies;

/// <summary>
/// 分割条几何唯一权威：比例 / 方向 / 栏宽 / 物理可表达域。
/// <para>方向感知基准：Vertical 沿宽、Horizontal 沿高（避免"比高还宽的横向分割"取错维度）。</para>
/// <para>夹取只在 <see cref="ResolveDistance"/> 发生一次；消费方以返回值同时作为写入值与比较目标，禁止二次夹取。</para>
/// </summary>
public static class SplitterGeometryPolicy
{
    /// <summary>比例缺省值（配置未声明/不可用）：0.5。</summary>
    public const double DefaultRatio = 0.5;

    /// <summary>比例合法域（闭区间 [0,1]；0/1 是拖拽可达的极端值）。</summary>
    public const double MinRatio = 0.0;
    public const double MaxRatio = 1.0;

    public static bool IsValidRatio(double ratio)
        => double.IsFinite(ratio) && ratio >= MinRatio && ratio <= MaxRatio;

    /// <summary>合法值原样返回；有限越界值夹取；NaN/Infinity 回退缺省值。</summary>
    public static double NormalizeRatio(double ratio)
        => IsValidRatio(ratio)
            ? ratio
            : double.IsFinite(ratio) ? Math.Clamp(ratio, MinRatio, MaxRatio) : DefaultRatio;

    /// <summary>方向回退：物理方向优先，物理不可得时按配置声明（缺省/非法 ⇒ Vertical）。</summary>
    public static SplitterAxis ResolveOrientation(SplitterAxis? physical, string? configured)
        => physical ?? (string.Equals(configured, "Horizontal", StringComparison.OrdinalIgnoreCase)
            ? SplitterAxis.Horizontal
            : SplitterAxis.Vertical);

    /// <summary>由比例 + 方向 + 容器尺寸结算分割条距离；尺寸 ≤ 0 或比例非有限返回 0。</summary>
    public static int Distance(double ratio, SplitterAxis axis, int width, int height)
    {
        if (!double.IsFinite(ratio))
            return 0;

        int dimension = axis == SplitterAxis.Vertical ? width : height;
        return dimension > 0 ? (int)Math.Round(ratio * dimension) : 0;
    }

    /// <summary>物理可表达域结算结果：夹取后的距离 + 是否发生夹取。</summary>
    public readonly struct DistanceResult
    {
        public DistanceResult(int value, bool clamped)
        {
            Value = value;
            Clamped = clamped;
        }

        /// <summary>夹取后距离（物理 px）：可直接写入，读回差 ≤ 1。</summary>
        public int Value { get; }

        /// <summary>true = 声明比例落在物理可表达域之外。</summary>
        public bool Clamped { get; }
    }

    /// <summary>
    /// 物理可表达域 [Panel1MinSize, dimension − Panel2MinSize − SplitterWidth] 的唯一夹取点。
    /// <para>极端窄容器（下界 &gt; 上界）显式降级到 Panel1MinSize：保写下界可达，Panel2MinSize 让位。</para>
    /// </summary>
    public static DistanceResult ResolveDistance(
        double ratio, SplitterAxis axis, int width, int height,
        int panel1MinSize, int panel2MinSize, int splitterWidth)
    {
        int dimension = axis == SplitterAxis.Vertical ? width : height;
        if (dimension <= 0 || !double.IsFinite(ratio))
            return new DistanceResult(0, false);

        int raw = Distance(ratio, axis, width, height);
        int lower = Math.Max(0, panel1MinSize);
        int upper = Math.Max(lower, dimension - Math.Max(0, panel2MinSize) - Math.Max(0, splitterWidth));
        int value = Math.Max(lower, Math.Min(raw, upper));
        return new DistanceResult(value, value != raw);
    }

    /// <summary>
    /// 单面板矩形：第一面板尺寸 = SplitterDistance，第二面板依栏宽偏移。
    /// 坐标相对父区，由调用方加父原点；面板几何与距离派生自同一比例/方向/栏宽。
    /// </summary>
    public static (int X, int Y, int Width, int Height) PanelRect(
        bool isFirst, double ratio, SplitterAxis axis, int width, int height, int barWidth)
    {
        barWidth = Math.Max(0, barWidth);
        int dist = Distance(ratio, axis, width, height);
        if (axis == SplitterAxis.Vertical)
        {
            var p1 = (0, 0, dist, height);
            var p2 = (dist + barWidth, 0, Math.Max(0, width - dist - barWidth), height);
            return isFirst ? p1 : p2;
        }

        var v1 = (0, 0, width, dist);
        var v2 = (0, dist + barWidth, width, Math.Max(0, height - dist - barWidth));
        return isFirst ? v1 : v2;
    }
}
