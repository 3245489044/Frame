using System.Collections.Generic;
using UiBackend;

namespace MathematicalAlgorithms.Lighting;

/// <summary>
/// σ 的读取口径（**唯一入口的选择轴**）：区分「交付结论」与「声明值」两种事实，不得混读。
/// <para><see cref="Delivery"/>：规格已含本算路的兑现结论（<see cref="SurfaceGlassSpec.ForDelivery"/> 之后），
/// σ=0 即本路径不模糊；CSS / 引擎 / CPU 正常路径用它。</para>
/// <para><see cref="Declaration"/>：只读声明与能力缺口，忽略「运行时没有背板」造成的摘除；
/// 载体自备页场（owner-draw 回退面）用它——规格摘 Blur 往往是因为引擎无背板，不等于本载体不该模糊。</para>
/// </summary>
public enum SurfaceBlurSigmaRead
{
    /// <summary>交付结论（规格已裁决本算路）。</summary>
    Delivery = 0,

    /// <summary>声明值（载体自备背板时使用）。</summary>
    Declaration = 1,
}

/// <summary>
/// 玻璃模糊 σ（DIP）的**唯一解析入口**：把「规格结论 / 声明体积 / 层字面量」收敛成一个数。
/// <para>货架上的三个真值源（<c>SurfaceGlassSpec.BlurSigma</c>、<c>glass_blur_per_depth × thickness</c>、
/// 层字面量 <c>blur</c>）只能在这里合并一次；载体与执行器不得各自再判一遍。</para>
/// </summary>
public static class SurfaceBlurSigma
{
    /// <summary>
    /// 解析本卡的背板模糊 σ（DIP）。
    /// <para><see cref="SurfaceBlurSigmaRead.Delivery"/>：规格存在即以其 <see cref="SurfaceGlassSpec.BlurSigma"/>
    /// 为真值（含预算/档位钳制与兑现视图的归零），规格缺席才落声明值。</para>
    /// <para><see cref="SurfaceBlurSigmaRead.Declaration"/>：只把「材质声明不采背板」
    /// （<see cref="SurfaceGlassSpec.BackdropSuppressed"/>）与「档位够不到 Blur」当否决项；
    /// <b>不</b>把运行时无背板（<see cref="SurfaceGlassSpec.OpticsDegrades"/>）当否决——载体自备页场时仍按声明模糊。</para>
    /// </summary>
    /// <param name="spec">本帧玻璃规格（null ⇒ 未装配）。</param>
    /// <param name="layers">已解析材质层（提供 thickness / blur 字面量；可为空）。</param>
    /// <param name="read">读取口径。</param>
    public static float ResolveDip(
        SurfaceGlassSpec? spec, IReadOnlyList<ResolvedLayerSpec>? layers, SurfaceBlurSigmaRead read)
    {
        if (read == SurfaceBlurSigmaRead.Delivery && spec is not null)
            return spec.BlurSigma > 0f ? spec.BlurSigma : 0f;

        var thickness = 0f;
        var declaredBlur = 0f;
        if (layers is not null)
        {
            for (var i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (layer.Kind != LayerPrimitive.Backdrop) continue;
                if (layer.Thickness is { } candidate && candidate > thickness) thickness = candidate;
                if (layer.Blur > declaredBlur) declaredBlur = layer.Blur;
            }
        }

        if (spec is { } declared)
        {
            // 材质自己声明不采背板 ⇒ 任何载体都不得凭空造模糊。
            if (declared.BackdropSuppressed) return 0f;
            // 档位够不到 Blur 是能力缺口，与「本帧没有背板」是两类事实。
            if (HasFeatureGap(declared, SurfaceGlassFeature.Blur)) return 0f;
            if (declared.BlurSigma > 0f) return declared.BlurSigma;
        }

        if (spec?.Optics.BlurPerDepth is { } perDepth && perDepth > 0f && thickness > 0f)
            return SurfaceGlassCompositionMath.BlurSigmaOf(thickness, perDepth);

        return declaredBlur;
    }

    private static bool HasFeatureGap(SurfaceGlassSpec spec, SurfaceGlassFeature feature)
    {
        var gaps = spec.FeatureGaps;
        for (var i = 0; i < gaps.Count; i++)
        {
            if (gaps[i].Feature == feature) return true;
        }

        return false;
    }
}
