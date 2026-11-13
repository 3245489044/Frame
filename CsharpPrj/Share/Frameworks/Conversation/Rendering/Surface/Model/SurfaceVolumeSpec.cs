#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 一个层体积的装配规格（**声明 → 体积**的唯一交接物）：下游据此构造穿透体积，不再回读声明。
/// <para>
/// 生成条件与声明契约同口径（<c>appearance.ushar:853-854</c>）：只有 <c>thickness &gt; 0</c> 的层才产体积；
/// 零厚薄片（显式 <c>0</c>）与未声明（<c>null</c>）都不产体积，且两者在 <see cref="ResolvedLayer"/> 上仍可区分。
/// </para>
/// <para>
/// <b>单位（唯一口径）</b>：<see cref="NearDepth"/>/<see cref="FarDepth"/>/<see cref="Thickness"/> 与 τ 都用
/// 「声明深度单位」（<c>appearance.ushar</c> 的中性体积坐标系，1 单位 = 1 个 z 步），σ 的单位是 1/声明深度单位。
/// 本链路**不乘任何 cm 桥**：需要 cm 时的唯一合法桥是 <c>PenetrationContract.CmPerDip = 2.54/96</c>（只用于
/// 「世界光学 1/cm ↔ 穿透 1/DIP」互转）；<c>SurfaceLightFieldProbe</c> 的 <c>0.6 cm/DIP</c> 只做 UI→世界格的
/// **位置**映射，与本链路无关。两桥混算会产生 22.68 倍静默错值，禁止。
/// </para>
/// </summary>
/// <param name="Slot">语义槽（panel_surface / bubble_surface…）。</param>
/// <param name="MaterialId">声明材质 id。</param>
/// <param name="Role">层角色。</param>
/// <param name="Primitive">图元（backdrop 是体积的采样面）。</param>
/// <param name="NearDepth">z 起点（声明深度单位；<c>null</c> = 该列未声明，下游必须显式裁决，不得当 0）。</param>
/// <param name="FarDepth">z 终点 = <see cref="NearDepth"/> + <see cref="Thickness"/>（两者恒一致，不设第二真值）。</param>
/// <param name="Thickness">占据长度（声明深度单位；&gt;0 才产本规格）。</param>
/// <param name="CornerRadius">生效圆角（DIP；与 <c>SurfaceDrawItem.Radius</c> 同源，不另起一套）。</param>
/// <param name="TransmittancePerDepthUnit">单位深度透射率 τ（<c>null</c> = 未声明）。</param>
/// <param name="SigmaPerDepth">消光系数 σ = −ln τ（1/声明深度单位；仅当 τ 未声明时为 <c>null</c>；声明了 τ 却没注入换算即 fail-fast）。</param>
/// <param name="Ior">折射率（<c>null</c> = 未声明）。</param>
/// <param name="TintArgb">介质吸收色（sRGB 8 位打包；<c>null</c> = 未声明）。线性化只在消费者唯一入口做。</param>
/// <param name="BlurPerDepth">随深度模糊系数（<c>null</c> = 未声明）。</param>
/// <param name="Overlap">相交行为（<c>null</c> = 未声明，下游自选缺省；不得读成「声明过 stack」）。</param>
public sealed record SurfaceVolumeSpec(
    string Slot,
    string MaterialId,
    string Role,
    string Primitive,
    float? NearDepth,
    float? FarDepth,
    float Thickness,
    float CornerRadius,
    float? TransmittancePerDepthUnit,
    float? SigmaPerDepth,
    float? Ior,
    int? TintArgb,
    float? BlurPerDepth,
    SurfaceOverlap? Overlap);

/// <summary>
/// 体积规格装配（**唯一入口**）：已解析材质 × 玻璃光学声明 → 逐层 <see cref="SurfaceVolumeSpec"/>。
/// <para>本类只做「取字段 + 汇一个规格」，不选层、不算像素、不回读声明。</para>
/// </summary>
public static class SurfaceVolumeAssembly
{
    /// <summary>
    /// 装配一个材质的全部体积（只含 <c>thickness &gt; 0</c> 的层；顺序 = 层栈顺序）。
    /// </summary>
    /// <param name="material">已解析材质（体积列与相交行为已就位）。</param>
    /// <param name="look">玻璃光学声明表（<c>null</c> ⇒ 光学字段全部未声明）。</param>
    /// <param name="sigmaPerDepthUnit">
    /// τ→σ 的换算函数。<b>唯一合法实现</b>是 <c>GameEditor.Surface.SurfaceGlassContract.SigmaPerDepthUnit</c>
    /// （Frame 不可反向引用引擎程序集，故由能同时看到两者的组合根 —— <c>GameEditor.Host</c> 一侧 —— 注入）。
    /// <para>契约：声明了 τ 而本参数为 <c>null</c> ⇒ <see cref="InvalidOperationException"/>（fail-fast）；
    /// 未声明 τ ⇒ σ 保持 <c>null</c>。两者是两个事实，禁以 null 静默走「无光学」路径。</para>
    /// </param>
    public static IReadOnlyList<SurfaceVolumeSpec> From(
        ResolvedMaterial material,
        SurfaceGlassLookTable? look,
        Func<float, float>? sigmaPerDepthUnit = null)
    {
        ArgumentNullException.ThrowIfNull(material);
        if (material.Layers.Count == 0) return Array.Empty<SurfaceVolumeSpec>();

        var specs = ResolvedLayerSpecProjection.ParseCached(material.Layers);
        var optics = look?.Optics ?? SurfaceGlassOptics.None;

        // τ 是全局声明（不随层变）：先定 σ 再逐层汇。声明了 τ 却没注入换算 = 接线缺陷，禁静默降级成「无光学」。
        float? sigmaPerDepth = null;
        if (optics.TransmittancePerDepthUnit is { } tau)
        {
            if (sigmaPerDepthUnit is null)
            {
                throw new InvalidOperationException(
                    "surface-volume:tau-declared-without-sigma-injection:" + material.Slot);
            }

            sigmaPerDepth = sigmaPerDepthUnit(tau);
        }

        var volumes = new List<SurfaceVolumeSpec>();
        for (var i = 0; i < specs.Specs.Count; i++)
        {
            var spec = specs.Specs[i];
            // 声明契约：只有 thickness > 0 才声明介质体积；未声明 / 显式 0 都不产体积（两者仍可在层上区分）。
            if (spec.Thickness is not > 0f) continue;

            var thickness = spec.Thickness.Value;
            var near = spec.Depth;
            volumes.Add(new SurfaceVolumeSpec(
                material.Slot,
                material.MaterialId,
                spec.Role,
                spec.Primitive,
                near,
                // Far 恒等于 Near + h（S5 双真值消除）：Near 未声明时 Far 同样不可定，不擅自补 0。
                near is { } nearDepth ? nearDepth + thickness : null,
                thickness,
                spec.CornerRadius(specs.MaterialRadius),
                optics.TransmittancePerDepthUnit,
                sigmaPerDepth,
                optics.Ior,
                optics.AbsorbColorArgb,
                optics.BlurPerDepth,
                material.Overlap));
        }

        return volumes;
    }
}
