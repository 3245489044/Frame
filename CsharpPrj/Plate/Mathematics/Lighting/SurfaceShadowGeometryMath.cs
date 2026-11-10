#nullable enable

using System;

namespace MathematicalAlgorithms.Lighting;

/// <summary>
/// 外阴影的**画布几何**（引擎侧）：阴影要落在卡片矩形之外，渲染目标必须比卡片大。
/// <para>口径：<see cref="ToPaddingPixels"/> 决定目标外扩；<see cref="ShadowBox"/> 决定阴影 item 盒相对卡片盒的外扩与下移。
/// 两处必须同源，否则阴影会被目标边界裁掉（这是「有 shadow 层却看不见阴影」的根因）。</para>
/// <para>本类型只吃标量：层的解析结果由调用方（帧泵）提取，数学层不依赖表面契约类型。</para>
/// </summary>
public static class SurfaceShadowGeometryMath
{
    /// <summary>目标单边最大外扩（像素）：防止异常 blur/spread 把目标撑爆。</summary>
    public const float MaxPaddingPixels = 64f;

    /// <summary>单条阴影层的可达半径（DIP）：<c>blur*1.5 + spread + max(|offsetX|,|offsetY|)</c>。</summary>
    /// <param name="blur">模糊半径（DIP）。</param>
    /// <param name="spread">扩散（DIP）。</param>
    /// <param name="offsetX">X 偏移（DIP）。</param>
    /// <param name="offsetY">Y 偏移（DIP）。</param>
    public static float ReachDip(float blur, float spread, float offsetX, float offsetY)
        => Math.Max(0f, blur) * 1.5f + Math.Max(0f, spread) + Math.Max(Math.Abs(offsetX), Math.Abs(offsetY));

    /// <summary>可达半径（DIP）→ 目标单边外扩（像素；0..<see cref="MaxPaddingPixels"/>）。</summary>
    /// <param name="reachDip">最大可达半径（DIP）。</param>
    /// <param name="scale">DIP → 像素。</param>
    public static int ToPaddingPixels(float reachDip, float scale)
        => scale <= 0f || reachDip <= 0f
            ? 0
            : Math.Clamp((int)Math.Ceiling(reachDip * scale), 0, (int)MaxPaddingPixels);

    /// <summary>阴影 item 盒相对卡片盒的外扩（像素）与下移（像素）。</summary>
    /// <param name="blur">模糊半径（DIP）。</param>
    /// <param name="spread">扩散（DIP）。</param>
    /// <param name="offsetY">Y 偏移（DIP）。</param>
    /// <param name="scale">DIP → 像素。</param>
    public static (int Inflate, float OffsetY) ShadowBox(float blur, float spread, float offsetY, float scale)
    {
        if (scale <= 0f) return (0, 0f);

        var inflate = (int)Math.Ceiling((Math.Max(0f, blur) + Math.Max(0f, spread)) * scale);
        return (Math.Max(0, inflate), Math.Max(0f, offsetY) * scale);
    }
}
