#nullable enable

using System;
using Modules.Foundations.Units;

namespace MathematicalAlgorithms.Surface;

/// <summary>
/// UI 缩放因子（**DeviceDpi / 96 的唯一出口**）。
/// <para>为什么必须唯一：宿主贴图、合成器、引擎绘制头、光照、文本收集器、HTML 视口各自写
/// <c>dpi / 96f</c> / <c>96f / dpi</c> / <c>pt * 96 / 72</c> 时，任一处漏乘/反乘都会表现为整体缩放错位，
/// 且各处不会随窗口尺寸/DPI 同时变化。收进本类型后，比例与双向换算只有一个实现。</para>
/// <para>契约：调用点只取 <see cref="FromDpi(int)"/> 构造的实例，再调 <see cref="DipToPx(float)"/> /
/// <see cref="PxToDip(float)"/> / <see cref="PointsToPx(float)"/>；**禁止**在调用点再写
/// <c>/96</c>、<c>96/</c>、<c>dpi / 96f</c>、<c>96f / dpi</c>、<c>pt * 96 / 72</c>。</para>
/// <para>实现：比值与换算委托 <see cref="DipUnitScale"/>（BCL-only 单源）；渲染侧取整策略显式声明为
/// <see cref="DipRoundingPolicy.ToEven"/>，与既有 <c>Math.Round</c> 逐值一致。</para>
/// <para>本类型只依赖 BCL（不引用 System.Drawing/WinForms），可被 Mathematics / Plate.Surface /
/// Plate.HtmlViewer / Share.SurfacePaint / Operation / FileDriven 共同消费。</para>
/// </summary>
public readonly record struct UiScale
{
    /// <summary>DIP 基准 DPI（96 DIP = 1 逻辑英寸）。</summary>
    public const int ContractDpi = DipUnitScale.ContractDpi;

    /// <summary>1 逻辑英寸 = 72 点（字体 pt → 96-DPI 像素的固定分母）。</summary>
    public const double PointsPerInch = 72.0;

    /// <summary>96 DPI 基准（1 DIP = 1 像素）。</summary>
    public static readonly UiScale Identity = new(ContractDpi);

    private UiScale(int dpi)
    {
        var unit = DipUnitScale.FromDpi(dpi);
        Dpi = unit.Dpi;
        Scale = unit.Scale;
        InverseScale = unit.InverseScale;
    }

    /// <summary>归一化设备 DPI（≤0 ⇒ <see cref="ContractDpi"/>）。</summary>
    public int Dpi { get; }

    /// <summary>像素 / DIP（= <see cref="Dpi"/> / 96）。</summary>
    public float Scale { get; }

    /// <summary>DIP / 像素（= 96 / <see cref="Dpi"/>）。</summary>
    public float InverseScale { get; }

    /// <summary>按设备 DPI 构造（≤0 按 96）。</summary>
    /// <param name="dpi">设备 DPI（控件/窗体/Graphics 报告值，可能为 0）。</param>
    public static UiScale FromDpi(int dpi) => new(dpi);

    /// <summary>按设备 DPI 构造（浮点入参取最近整数；NaN/Inf/≤0 按 96）。</summary>
    /// <param name="dpi">设备 DPI（如 <c>Graphics.DpiX</c>）。</param>
    public static UiScale FromDpi(float dpi) => new(DipUnitScale.FromDpi(dpi).Dpi);

    /// <summary>DIP → 像素（浮点，不取整）。</summary>
    /// <param name="dip">逻辑像素（DIP）。</param>
    public float DipToPx(float dip) => DipUnitScale.FromDpi(Dpi).DipToPx(dip);

    /// <summary>DIP → 整数像素（最近像素；取整策略 = <see cref="DipRoundingPolicy.ToEven"/>）。</summary>
    /// <param name="dip">逻辑像素（DIP）。</param>
    public int DipToPxRound(float dip) =>
        DipUnitScale.FromDpi(Dpi).DipToPxRounded(dip, DipRoundingPolicy.ToEven);

    /// <summary>像素 → DIP（浮点，不取整）。</summary>
    /// <param name="px">设备像素。</param>
    public float PxToDip(float px) => DipUnitScale.FromDpi(Dpi).PxToDip(px);

    /// <summary>像素 → 整数 DIP（最近像素；取整策略 = <see cref="DipRoundingPolicy.ToEven"/>）。</summary>
    /// <param name="px">设备像素。</param>
    public int PxToDipRound(float px) =>
        DipUnitScale.FromDpi(Dpi).PxToDipRounded(px, DipRoundingPolicy.ToEven);

    /// <summary>字体点 → 96-DPI 像素（= <c>points * 96 / 72</c>；与设备 DPI 无关的设计单位）。</summary>
    /// <param name="points">字体点（pt）。</param>
    public static float PointsToPx(float points) => (float)(points * ContractDpi / PointsPerInch);

    /// <summary>
    /// DPI 一致性判据：两个轴向比例必须相等，且都等于 <c>DeviceDpi / 96</c>。
    /// <para>唯一实现：健康面/断言/排障都读本方法，不再各自写容差比较。</para>
    /// </summary>
    /// <param name="scaleX">X 轴比例（像素/DIP）。</param>
    /// <param name="scaleY">Y 轴比例（像素/DIP）。</param>
    /// <param name="dpi">设备 DPI（≤0 按 96）。</param>
    /// <param name="mismatch">不一致原因（一致时为 null）。</param>
    /// <param name="tolerance">允许误差（默认 0.01）。</param>
    public static bool IsDpiConsistent(
        float scaleX, float scaleY, int dpi, out string? mismatch, float tolerance = 0.01f)
    {
        var expected = FromDpi(dpi).Scale;
        if (Math.Abs(scaleX - scaleY) > tolerance)
        {
            mismatch = "scaleX!=scaleY";
            return false;
        }

        if (Math.Abs(scaleX - expected) > tolerance)
        {
            mismatch = "scale!=dpi/96";
            return false;
        }

        mismatch = null;
        return true;
    }
}
