#nullable enable

namespace MathematicalAlgorithms.Lighting;

/// <summary>
/// 玻璃合成的**像素空间**口径（引擎着色器与宿主泵共用，禁两侧各写字面量）。
/// <para>玻璃参数（模糊/折射/色散强度）是档位给出的**无量纲强度**，必须由本类换算成像素位移；
/// 直接把强度当 UV 用会让折射退化成亚像素级、视觉上等于没做。</para>
/// </summary>
public static class SurfaceGlassCompositionMath
{
    /// <summary>折射强度 1.0 对应的最大像素位移（作用于卡片边缘、edgeProx=1 处）。</summary>
    public const float RefractionPixelScale = 26f;

    /// <summary>色散强度 1.0 对应的最大像素位移（R/B 通道各偏一半）。</summary>
    public const float DispersionPixelScale = 9f;

    /// <summary>
    /// 玻璃基底的最大输出不透明度。
    /// <para>必须严格小于 1：玻璃是**叠加层**，下层填充与描边要能透出；等于 1 会整块覆盖下层。</para>
    /// </summary>
    public const float TransmissionAlpha = 0.78f;

    /// <summary>边缘倒角宽度相对圆角半径的比例（决定折射/色散的作用带宽度）。</summary>
    public const float BevelRadiusRatio = 0.35f;

    /// <summary>倒角最小宽度（像素）：小圆角也要有可见的边缘带。</summary>
    public const float MinBevelPixels = 8f;

    /// <summary>
    /// 把背景纹理原点换算成**卡片相对**原点（DIP）。
    /// <para>背景帧的 <c>OriginX/Y</c> 是屏幕 DIP；着色器需要的是「卡片左上角在背景纹理里的位置」。</para>
    /// </summary>
    public static float CardRelativeOrigin(float backdropOriginDip, double cardOriginDip)
        => (float)(backdropOriginDip - cardOriginDip);

    /// <summary>
    /// 同一换算的像素形式（按背景自身 DPI）。
    /// <para><paramref name="backdropDpi"/> ≤ 0（DPI 未知/控件未就绪）时按 96 DPI 处理，即 1.0 倍 —— 这是本函数对
    /// 「DPI 无效」的唯一定义，调用方不得再自行写 <c>dpi &gt; 0 ? dpi/96f : 1f</c> 或裸 <c>dpi/96f</c>。</para>
    /// </summary>
    public static float ToBackdropPixels(float dip, int backdropDpi)
    {
        var scale = backdropDpi > 0 ? backdropDpi / 96f : 1f;
        return dip * scale;
    }
}
