#nullable enable

using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 已解析的绘制参数（**强类型**）：帧计划不携带令牌名与原始文本，解析只在 L1 事实层做一次。
/// <para>null = 该算子不使用此参数（不是缺值）；真正缺值必须由计划阶段记为原因，不得在执行器里静默取默认。</para>
/// </summary>
/// <param name="ColorArgb">主色（打包 ARGB）。</param>
/// <param name="WidthDip">厚度（DIP；stroke/innerShadow）。</param>
/// <param name="RadiusDip">圆角半径（DIP）。</param>
/// <param name="BlurSigmaDip">模糊 σ（DIP）。</param>
/// <param name="OffsetXDip">水平偏移（DIP）。</param>
/// <param name="OffsetYDip">垂直偏移（DIP）。</param>
/// <param name="SpreadDip">扩散（DIP）。</param>
/// <param name="Strength">强度（0..1）。</param>
/// <param name="Gradient">渐变色标（Fill 专用；null ⇒ 纯色填充）。</param>
/// <param name="AngleDeg">角度（度；gradient 方向 / specular 受光角）。</param>
/// <param name="Mode">高光形态（band / edge / spot；空 = 未声明）。</param>
/// <param name="AssetKey">贴图资源键（texture/decal；空 = 无资源）。</param>
/// <param name="Sides">受光边（innerShadow/specular；空 = 全边）。</param>
public readonly record struct SurfaceDrawParams(
    int? ColorArgb = null,
    float? WidthDip = null,
    float? RadiusDip = null,
    float? BlurSigmaDip = null,
    float? OffsetXDip = null,
    float? OffsetYDip = null,
    float? SpreadDip = null,
    float? Strength = null,
    IReadOnlyList<SurfaceGradientStop>? Gradient = null,
    float? AngleDeg = null,
    string? Mode = null,
    string? AssetKey = null,
    string? Sides = null)
{
    /// <summary>空参数（仅算子自带语义时使用）。</summary>
    public static readonly SurfaceDrawParams Empty = default;
}
