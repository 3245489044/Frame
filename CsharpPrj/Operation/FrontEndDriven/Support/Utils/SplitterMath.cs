#nullable enable

using System.Windows.Forms;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Policies;

namespace FrontEndDriven.Shared.Utils;

/// <summary>
/// Splitter 距离计算唯一权威（E1 收敛）。
/// 结算与夹取已下沉到 <see cref="SplitterGeometryPolicy"/>（Modules.Frameworks.LayoutKernel），
/// 本类只保留 WinForms <see cref="Orientation"/> 的适配，避免平台枚举污染内核。
/// 消费方：LayoutProjector（反应式布局投影）与 Ports.CalculateSplitterDistance（快照收集）。
/// </summary>
public static class SplitterMath
{
    /// <summary>比例缺省值（配置未声明/不可用时）：0.5。</summary>
    public const double DefaultRatio = SplitterGeometryPolicy.DefaultRatio;

    /// <summary>比例合法域（闭区间 [0,1]；0/1 是拖拽可达的极端值）。校验与夹取共用此定义。</summary>
    public const double MinRatio = SplitterGeometryPolicy.MinRatio;
    public const double MaxRatio = SplitterGeometryPolicy.MaxRatio;

    /// <summary>比例是否合法：有限且落在 [MinRatio, MaxRatio]。</summary>
    public static bool IsValidRatio(double ratio) => SplitterGeometryPolicy.IsValidRatio(ratio);

    /// <summary>比例唯一归一化入口：合法原样返回；有限越界夹取；不可解析回退缺省值。</summary>
    public static double NormalizeRatio(double ratio) => SplitterGeometryPolicy.NormalizeRatio(ratio);

    /// <summary>方向回退唯一真源：物理 Orientation 优先，缺失时按配置声明解析（缺省/非法 ⇒ Vertical）。</summary>
    public static Orientation ResolveOrientation(Orientation? physical, string? configured)
        => ToOrientation(SplitterGeometryPolicy.ResolveOrientation(
            physical.HasValue ? ToAxis(physical.Value) : null, configured));

    /// <summary>由比例 + 方向 + 容器尺寸结算 SplitterDistance；尺寸 ≤ 0 返回 0。</summary>
    public static int Distance(double ratio, Orientation orientation, int width, int height)
        => SplitterGeometryPolicy.Distance(ratio, ToAxis(orientation), width, height);

    /// <summary>物理可表达域结算结果：夹取后的距离 + 是否发生夹取。</summary>
    public readonly struct DistanceResult
    {
        public DistanceResult(int value, bool clamped)
        {
            Value = value;
            Clamped = clamped;
        }

        /// <summary>夹取后的分割条距离（物理 px）：可直接写入 SplitterDistance，读回差 ≤ 1。</summary>
        public int Value { get; }

        /// <summary>true = 声明比例落在物理可表达域之外。</summary>
        public bool Clamped { get; }
    }

    /// <summary>
    /// 物理可表达域 <c>[Panel1MinSize, dimension − Panel2MinSize − SplitterWidth]</c> 的唯一夹取点。
    /// 消费方以返回值同时作为写入值与比较目标，禁止在适配器/调用点再夹一次。
    /// </summary>
    public static DistanceResult ResolveDistance(
        double ratio, Orientation orientation, int width, int height,
        int panel1MinSize, int panel2MinSize, int splitterWidth)
    {
        var result = SplitterGeometryPolicy.ResolveDistance(
            ratio, ToAxis(orientation), width, height, panel1MinSize, panel2MinSize, splitterWidth);
        return new DistanceResult(result.Value, result.Clamped);
    }

    /// <summary>单面板矩形（Panel1/Panel2）：坐标相对父区，由调用方加父原点。</summary>
    public static (int X, int Y, int Width, int Height) PanelRect(
        bool isFirst, double ratio, Orientation orientation, int width, int height, int barWidth)
        => SplitterGeometryPolicy.PanelRect(isFirst, ratio, ToAxis(orientation), width, height, barWidth);

    private static SplitterAxis ToAxis(Orientation orientation)
        => orientation == Orientation.Vertical ? SplitterAxis.Vertical : SplitterAxis.Horizontal;

    private static Orientation ToOrientation(SplitterAxis axis)
        => axis == SplitterAxis.Vertical ? Orientation.Vertical : Orientation.Horizontal;
}
