#nullable enable

using System;
using System.Windows.Forms;

namespace FrontEndDriven.Shared.Utils;

/// <summary>
/// Splitter 距离计算单一权威（E1 收敛）。
/// 方向感知基准——Vertical 沿宽、Horizontal 沿高，消除
/// 「比高还宽的横向分割 / 比宽还高的纵向分割」取错基准维度（Math.Max）的缺陷。
/// 消费方：LayoutProjector（反应式布局投影）与 Ports.CalculateSplitterDistance（快照收集）——
/// 二者此前各自实现、基准漂移（收集端残留 Math.Max），现统一经本方法结算。
/// </summary>
public static class SplitterMath
{
    /// <summary>比例缺省值（配置未声明/不可用时）：0.5。</summary>
    public const double DefaultRatio = 0.5;

    /// <summary>比例合法域（闭区间 [0,1]；0/1 是拖拽可达的极端值）。校验与夹取共用此定义。</summary>
    public const double MinRatio = 0.0;
    public const double MaxRatio = 1.0;

    /// <summary>
    /// 比例是否合法：有限且落在 [MinRatio, MaxRatio]。
    /// 校验（LayoutValidator）与结算（SplitterLayoutSolver）共用本判定，禁止各处再写「NaN 判定 + 区间判断」的组合。
    /// </summary>
    public static bool IsValidRatio(double ratio)
        => double.IsFinite(ratio) && ratio >= MinRatio && ratio <= MaxRatio;

    /// <summary>
    /// 比例唯一归一化入口：合法值原样返回；有限越界值夹取到 [MinRatio, MaxRatio]；
    /// NaN/Infinity 等不可解析值回退 <see cref="DefaultRatio"/>（与布局缺省兜底一致）。
    /// 写入 ECS/config 前（ConfigDrivenControlFactory、拖拽回写）必须经本函数，避免「四处四种处理」。
    /// </summary>
    public static double NormalizeRatio(double ratio)
        => IsValidRatio(ratio)
            ? ratio
            : double.IsFinite(ratio) ? Math.Clamp(ratio, MinRatio, MaxRatio) : DefaultRatio;

    /// <summary>
    /// 方向回退唯一真源：物理 Orientation 优先（用户可拖拽/热重排改变），物理控件不可得时按配置声明解析。
    /// 配置缺省/非法 ⇒ Vertical（历史默认）。布局结算（SplitterLayoutSolver）与快照收集（Ports）共用本函数，
    /// 禁止各自再写「恒定 Vertical」或「只解析配置」的第二套回退。
    /// </summary>
    public static Orientation ResolveOrientation(Orientation? physical, string? configured)
        => physical ?? (string.Equals(configured, "Horizontal", StringComparison.OrdinalIgnoreCase)
            ? Orientation.Horizontal
            : Orientation.Vertical);

    /// <summary>由比例 + 方向 + 容器尺寸结算 SplitterDistance；尺寸 ≤ 0 返回 0。</summary>
    public static int Distance(double ratio, Orientation orientation, int width, int height)
    {
        // E-14/E-12：NaN/Infinity 比例必须显式归零，否则 (int)Math.Round 产出异常几何。
        if (!double.IsFinite(ratio)) return 0;
        int dimension = orientation == Orientation.Vertical ? width : height;
        return dimension > 0 ? (int)System.Math.Round(ratio * dimension) : 0;
    }

    /// <summary>物理可表达域结算结果：夹取后的距离 + 是否发生夹取（声明比例越过物理域的证据）。</summary>
    public readonly struct DistanceResult
    {
        public DistanceResult(int value, bool clamped)
        {
            Value = value;
            Clamped = clamped;
        }

        /// <summary>夹取后的分割条距离（物理 px）：可直接写入 SplitterDistance，读回差 ≤ 1。</summary>
        public int Value { get; }

        /// <summary>true = 声明比例落在物理可表达域之外（Panel1MinSize / Panel2MinSize / SplitterWidth 边界带）。</summary>
        public bool Clamped { get; }
    }

    /// <summary>
    /// 物理可表达域结算（夹取前置的唯一实现）：SplitterDistance 的可写域是
    /// <c>[Panel1MinSize, dimension − Panel2MinSize − SplitterWidth]</c>，而比例域是 <c>[0,1]</c>，两者不等。
    /// 声明比例落在边界带时若按原始值写入，平台会自行钳制，读回差恒 &gt; 1 ⇒ 投影每趟判「需重写」，跑满
    /// <c>MaxProjectionPasses</c> 仍不收敛。夹取必须在声明侧闭合（本方法为唯一夹取点）：
    /// 消费方以 <see cref="DistanceResult.Value"/> 同时作为写入值与比较目标，禁止在适配器/调用点再夹一次。
    /// <para>极端窄容器（下界 &gt; 上界，两个 Min 不可同时满足）显式降级到 Panel1MinSize：保写下界可达，Panel2MinSize 让位。</para>
    /// </summary>
    public static DistanceResult ResolveDistance(
        double ratio, Orientation orientation, int width, int height,
        int panel1MinSize, int panel2MinSize, int splitterWidth)
    {
        int dimension = orientation == Orientation.Vertical ? width : height;
        if (dimension <= 0 || !double.IsFinite(ratio))
            return new DistanceResult(0, false);

        int raw = Distance(ratio, orientation, width, height);
        int lower = System.Math.Max(0, panel1MinSize);
        int upper = System.Math.Max(lower, dimension - System.Math.Max(0, panel2MinSize) - System.Math.Max(0, splitterWidth));
        int value = System.Math.Max(lower, System.Math.Min(raw, upper));
        return new DistanceResult(value, value != raw);
    }

    /// <summary>
    /// 单面板矩形（Panel1/Panel2）统一结算：第一面板尺寸 = SplitterDistance，第二面板依栏宽偏移。
    /// E1·收敛：消解 LayoutSystem 此前「固定栏宽 4 手工近似」与 LayoutProjector「真实 Distance 投影」的口径分叉——
    /// 面板几何与 Distance 派生自同一比例 + 方向 + 栏宽，单一权威。坐标为面板自身（父区相对），由调用方加父原点。
    /// </summary>
    public static (int X, int Y, int Width, int Height) PanelRect(
        bool isFirst, double ratio, Orientation orientation, int width, int height, int barWidth)
    {
        barWidth = Math.Max(0, barWidth);
        int dist = Distance(ratio, orientation, width, height);
        if (orientation == Orientation.Vertical)
        {
            var p1 = (0, 0, dist, height);
            var p2 = (dist + barWidth, 0, Math.Max(0, width - dist - barWidth), height);
            return isFirst ? p1 : p2;
        }
        else
        {
            var p1 = (0, 0, width, dist);
            var p2 = (0, dist + barWidth, width, Math.Max(0, height - dist - barWidth));
            return isFirst ? p1 : p2;
        }
    }
}
