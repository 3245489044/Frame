#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace MathematicalAlgorithms.Lighting;

/// <summary>
/// 外阴影的**画布几何**（引擎侧）：阴影要落在卡片矩形之外，渲染目标必须比卡片大。
/// <para>口径：<c>PaddingPixels</c> 决定目标外扩；<c>ShadowBox</c> 决定阴影 item 盒相对卡片盒的外扩与下移。
/// 两处必须同源，否则阴影会被目标边界裁掉（这是「有 shadow 层却看不见阴影」的根因）。</para>
/// </summary>
public static class SurfaceShadowGeometryMath
{
    /// <summary>目标单边最大外扩（像素）：防止异常 blur/spread 把目标撑爆。</summary>
    public const float MaxPaddingPixels = 64f;

    /// <summary>卡片为容纳外阴影所需的单边外扩（像素）。</summary>
    /// <param name="specs">已解析层（只取 <see cref="LayerPrimitive.Shadow"/>）。</param>
    /// <param name="scale">DIP → 像素。</param>
    public static int PaddingPixels(IReadOnlyList<ResolvedLayerSpec>? specs, float scale)
    {
        if (specs is null || scale <= 0f) return 0;

        var reach = 0f;
        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            if (spec.Kind != LayerPrimitive.Shadow) continue;

            var blur = Math.Max(0f, spec.Blur);
            var spread = Math.Max(0f, spec.Spread);
            var offset = Math.Max(Math.Abs(spec.OffsetX), Math.Abs(spec.OffsetY));
            var candidate = blur * 1.5f + spread + offset;
            if (candidate > reach) reach = candidate;
        }

        var pixels = (int)Math.Ceiling(reach * scale);
        return Math.Clamp(pixels, 0, (int)MaxPaddingPixels);
    }

    /// <summary>阴影 item 盒相对卡片盒的外扩（像素）与下移（像素）。</summary>
    public static (int Inflate, float OffsetY) ShadowBox(ResolvedLayerSpec spec, float scale)
    {
        if (scale <= 0f) return (0, 0f);

        var blur = Math.Max(0f, spec.Blur);
        var spread = Math.Max(0f, spec.Spread);
        var inflate = (int)Math.Ceiling((blur + spread) * scale);
        return (Math.Max(0, inflate), Math.Max(0f, spec.OffsetY) * scale);
    }
}
