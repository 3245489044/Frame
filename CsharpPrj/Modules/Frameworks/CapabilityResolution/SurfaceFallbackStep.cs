#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.CapabilityResolution;

/// <summary>
/// 材质回落梯度（L0–L5）：数值越大越远离玻璃。属性通道最低允许 <see cref="L2SolidFace"/>；
/// <see cref="L3ParentCompositeFace"/> 及以下只能用于显式 NonGlass/Unsupported 族。
/// </summary>
public enum SurfaceFallbackStep
{
    /// <summary>L0：完整层栈（含 backdrop/specular）；draw 通道且无降级。</summary>
    L0Full = 0,

    /// <summary>L1：保留 fill/edge，仅失去真模糊/高光；draw 通道降级。</summary>
    L1Emulated = 1,

    /// <summary>L2：fill 预合成成 A=255 实心玻璃面（属性通道的最低档）。</summary>
    L2SolidFace = 2,

    /// <summary>L3：取父级 SurfaceFace 的代表色（无自身材质时的最低玻璃档）。</summary>
    L3ParentCompositeFace = 3,

    /// <summary>L4：仅旧样式 accent 作为 tint（有业务色、无材质）。</summary>
    L4AccentTintFace = 4,

    /// <summary>L5：无法进入任何肌理，保留原生/系统面；仅 NonGlass/Unsupported 允许。</summary>
    L5Unsupported = 5,
}

/// <summary>
/// 回落梯度的**唯一裁决结果**：原始档、生效档与「是否越过最低档」一次给出。
/// <para>原始档是能力/声明协商的事实；生效档只在 <see cref="RequiresGlass"/> 为真且越级时被拉回最低档。
/// 两者不得互相冒充：调用方要「为什么降级」读 <see cref="Step"/>，要「最终画到哪一档」读 <see cref="EffectiveStep"/>。</para>
/// </summary>
/// <param name="Step">解析实际落到的档位（未经最低档拉回）。</param>
/// <param name="EffectiveStep">对玻璃族施加最低档约束后的生效档位。</param>
/// <param name="MinimumStep">族声明的最低档（null = 未声明，不做最低档裁决）。</param>
/// <param name="BelowMinimum">原始档是否越过最低档。</param>
/// <param name="RequiresGlass">是否要求玻璃面（= <c>SurfaceFallbackPolicy.RequireGlassFace</c>）。</param>
public readonly record struct SurfaceFallbackJudgment(
    SurfaceFallbackStep Step,
    SurfaceFallbackStep EffectiveStep,
    SurfaceFallbackStep? MinimumStep,
    bool BelowMinimum,
    bool RequiresGlass)
{
    /// <summary>是否发生降级（L0 之外都算）。</summary>
    public bool Degraded => Step != SurfaceFallbackStep.L0Full;

    /// <summary>是否丢失玻璃仿真（L3 及以下：取父面/强调色/不可表达）。</summary>
    public bool GlassSimulationLost => Step > SurfaceFallbackStep.L2SolidFace;

    /// <summary>降级原因码（L0 且未越级 ⇒ 空串）。</summary>
    public string Reason => BelowMinimum
        ? "below-minimum:" + Step + ">" + MinimumStep
        : Degraded ? "glass-degraded" : string.Empty;
}

/// <summary>
/// 回落梯度的**唯一裁决入口**：档位比较 + 玻璃族最低档拉回（L0–L5）。
/// <para>本类只做与业务无关的档位裁决，不选材质、不改层栈；材质与层栈仍由解析器给出。</para>
/// </summary>
public static class FallbackLadder
{
    /// <summary>数值越小越接近完整玻璃；<paramref name="step"/> 大于 <paramref name="minimum"/> 即越级降级。</summary>
    /// <param name="step">实际档位。</param>
    /// <param name="minimum">允许的最低档。</param>
    public static bool MeetsMinimum(SurfaceFallbackStep step, SurfaceFallbackStep minimum)
        => (int)step <= (int)minimum;

    /// <summary>
    /// 一次裁决：原始档 + 未声明最低档时不裁决 + 玻璃族拉回最低档。
    /// </summary>
    /// <param name="step">解析实际落到的档位。</param>
    /// <param name="minimum">族最低档（null = 未声明）。</param>
    /// <param name="requiresGlass">是否要求玻璃面。</param>
    public static SurfaceFallbackJudgment Judge(
        SurfaceFallbackStep step, SurfaceFallbackStep? minimum, bool requiresGlass)
    {
        var below = minimum is { } declared && !MeetsMinimum(step, declared);
        var effective = requiresGlass && below ? minimum!.Value : step;
        return new(step, effective, minimum, below, requiresGlass);
    }
}

/// <summary>
/// 回落梯度的**基础判据**（实心面识别 + 档位比较，委托 <see cref="FallbackLadder"/>）。
/// <para>
/// 等级裁决的唯一入口是 <see cref="SurfaceFaceFallbackPolicy"/>（按能力协商与声明事实决定）；本类只提供与业务无关的谓词，
/// 不再按通道名映射档位，避免「通道名 → 档位」的隐式级联各写一份。
/// </para>
/// </summary>
public static class SurfaceFallbackStepPolicy
{
    /// <summary>层栈是否含可承载的实心面（<c>fill</c>/<c>gradient</c>）。</summary>
    /// <param name="layers">已解析层栈。</param>
    public static bool HasSolidFace(IReadOnlyList<ResolvedLayer> layers)
        => layers.Any(layer =>
            string.Equals(layer.Primitive, "fill", StringComparison.Ordinal)
            || string.Equals(layer.Primitive, "gradient", StringComparison.Ordinal));

    /// <summary>
    /// 族声明的最低档是否满足（委托 <see cref="FallbackLadder.MeetsMinimum"/>，不构成第二套判据）。
    /// </summary>
    /// <param name="step">实际落到的档位。</param>
    /// <param name="minimum">族声明允许的最低档（<see cref="SurfaceControlFamilySpec.MinimumStep"/>）。</param>
    public static bool MeetsMinimum(SurfaceFallbackStep step, SurfaceFallbackStep minimum)
        => FallbackLadder.MeetsMinimum(step, minimum);

    /// <summary>
    /// C2 回落梯度闸门：玻璃族越过最低档 ⇒ 拉回最低档并交由调用方可见化（<paramref name="required"/> = RequireGlassFace）。
    /// <para>只做档位裁决，不改材质选择（材质仍单源由解析器给出）。</para>
    /// </summary>
    /// <param name="step">实际落到的档位。</param>
    /// <param name="minimum">族最低档。</param>
    /// <param name="required">是否要求玻璃面（= <c>SurfaceFallbackPolicy.RequireGlassFace</c>）。</param>
    public static SurfaceFallbackStep EnforceMinimum(
        SurfaceFallbackStep step, SurfaceFallbackStep minimum, bool required)
        => FallbackLadder.Judge(step, minimum, required).EffectiveStep;
}
