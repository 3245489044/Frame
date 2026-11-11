#nullable enable

using System;
using System.Drawing;
using UiBackend;

namespace Share.SurfacePaint.Geometry;

/// <summary>
/// 指针影响判定**唯一真源**：面矩形（卡 + 材质 pad）到指针锚点的最近点距离是否落在光斑可达半径内。
/// <para>为什么必须唯一：宿主生成「被指针命中的卡集合」、合成器判定「该卡外观是否含指针成员」必须给出
/// 同一个答案；两处各写一份距离公式会表现为「宿主认为没命中、合成器认为命中」这类不可复现的重绘/不重绘。</para>
/// <para>半径安全系数 <see cref="SafetyFactor"/> 只允许出现在本文件：光斑落笔时还会乘材质半径系数
/// （0.25..1.2，见 <c>SurfaceLayerMath.SpotRadiusFactor</c>），取上限做保守判定 —— 宁可多算一帧也不漏真实变化。</para>
/// </summary>
public static class SurfacePointerInfluence
{
    /// <summary>光斑半径安全系数（材质半径系数上限；唯一取值点）。</summary>
    public const float SafetyFactor = 1.2f;

    /// <summary>
    /// 指针是否影响该面。
    /// </summary>
    /// <param name="faceBoundsDip">面矩形（屏幕 DIP；**含材质外扩 pad**，不是控件矩形）。</param>
    /// <param name="pointerXDip">指针锚点屏幕 X（DIP）。</param>
    /// <param name="pointerYDip">指针锚点屏幕 Y（DIP）。</param>
    /// <param name="pointerRadiusDip">光斑半径（DIP；未乘安全系数）。</param>
    public static bool Touches(
        RectangleF faceBoundsDip, float pointerXDip, float pointerYDip, float pointerRadiusDip)
    {
        if (pointerRadiusDip <= 0f) return false;
        if (faceBoundsDip.Width <= 0f || faceBoundsDip.Height <= 0f) return false;

        var radius = pointerRadiusDip * SafetyFactor;
        var radiusSquared = (double)radius * radius;

        var nearestX = Math.Clamp(pointerXDip, faceBoundsDip.Left, faceBoundsDip.Right);
        var nearestY = Math.Clamp(pointerYDip, faceBoundsDip.Top, faceBoundsDip.Bottom);
        var dx = pointerXDip - nearestX;
        var dy = pointerYDip - nearestY;
        return (double)dx * dx + (double)dy * dy <= radiusSquared;
    }

    /// <summary>
    /// 指针发射体版本（**调用方首选**）：宿主与合成器都只经此重载判定，避免各自从光态里拆字段。
    /// <para>非 <see cref="SurfaceLightEmitterKind.Pointer"/> 成员一律不命中：环境光不表示指针位置。</para>
    /// </summary>
    /// <param name="faceBoundsDip">面矩形（屏幕 DIP；含材质外扩 pad）。</param>
    /// <param name="emitter">指针发射体（屏幕 DIP；取 <c>ScreenX/ScreenY/RadiusDips</c>）。</param>
    public static bool Touches(RectangleF faceBoundsDip, in SurfaceLightEmitter emitter)
        => emitter.Kind == SurfaceLightEmitterKind.Pointer
           && Touches(faceBoundsDip, emitter.ScreenX, emitter.ScreenY, emitter.RadiusDips);
}
