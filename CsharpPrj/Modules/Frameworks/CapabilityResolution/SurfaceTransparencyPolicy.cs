#nullable enable

using System;

namespace Modules.CapabilityResolution;

/// <summary>面的 alpha 处理方式（受控词）。</summary>
public enum SurfaceAlphaHandling
{
    /// <summary>保留声明 alpha（面可透，交给合成/上屏链）。</summary>
    Preserve = 0,

    /// <summary>宿主预合成成 A=255（面不可透；解析期按不透明值域放行）。</summary>
    PrecompositeOpaque = 1,

    /// <summary>面不可表达（该通道没有任何可用实心面图元）。</summary>
    Unavailable = 2,
}

/// <summary>层栈解析策略（由「该通道能否承载 backdrop」决定，不按通道名判）。</summary>
public enum SurfaceFaceStrategy
{
    /// <summary>完整层栈：降级即回退到 fallback 材质。</summary>
    Full = 0,

    /// <summary>梯度层栈：降级但仍有实心面 ⇒ 保留直接层，不换材质。</summary>
    Graded = 1,
}

/// <summary>解析前的事实（全部来自能力协商与声明，不含阈值常量）。</summary>
/// <param name="Alpha">由面能力推出的 alpha 处理方式。</param>
/// <param name="Strategy">层栈解析策略。</param>
/// <param name="DeclaresBackdrop">材质自身是否声明了 backdrop 层（真玻璃的唯一声明证据）。</param>
public readonly record struct SurfaceTransparencyPlan(
    SurfaceAlphaHandling Alpha,
    SurfaceFaceStrategy Strategy,
    bool DeclaresBackdrop);

/// <summary>解析后的事实（实际层栈结果）。</summary>
/// <param name="Plan">解析前协商结果。</param>
/// <param name="HasSolidFace">生效层栈是否仍含 fill/gradient。</param>
/// <param name="Degraded">解析是否发生降级（不支持/回退/值域越界）。</param>
/// <param name="FallbackUsed">实际生效的回退材质名（null = 未回退）。</param>
public readonly record struct SurfaceTransparencyFacts(
    SurfaceTransparencyPlan Plan,
    bool HasSolidFace,
    bool Degraded,
    string? FallbackUsed);

/// <summary>决策产物：落哪一级 + alpha 怎么处理 + 降级原因码。</summary>
/// <param name="Step">回落梯度（L0–L5）。</param>
/// <param name="Alpha">alpha 处理方式。</param>
/// <param name="Strategy">层栈解析策略。</param>
/// <param name="Degraded">该面是否发生（可见的）降级。</param>
/// <param name="Reason">降级原因码（空 = 无降级；非空必须入账，禁静默）。</param>
public readonly record struct SurfaceTransparencyDecision(
    SurfaceFallbackStep Step,
    SurfaceAlphaHandling Alpha,
    SurfaceFaceStrategy Strategy,
    bool Degraded,
    string Reason);

/// <summary>
/// 面透明策略（**唯一裁决点**）：事实 → 等级 + alpha 处理。
/// <para>
/// 判据轴只有两条：<b>能力协商</b>（该通道的面图元能否承载 alpha / backdrop）与<b>声明事实</b>（材质是否声明了 backdrop、解析后是否仍有实心面）。
/// 本类不认识载体名、不读宿主状态、不含档位阈值；调用方只负责喂事实。
/// </para>
/// <para>缺省语义：面能力未声明 ⇒ <see cref="SurfaceAlphaHandling.Unavailable"/>（L5），不猜测「可透」。</para>
/// </summary>
public static class SurfaceTransparencyPolicy
{
    /// <summary>原因码：该通道面图元只接受不透明值（alpha 被预合成）。</summary>
    public const string ReasonAlphaOpaqueOnly = "alpha-opaque-only";

    /// <summary>原因码：无可用实心面图元。</summary>
    public const string ReasonNoSolidFace = "no-solid-face";

    /// <summary>原因码：面图元不可表达。</summary>
    public const string ReasonFaceUnsupported = "face-unsupported";

    /// <summary>原因码：可透面在解析期降级（真模糊/高光丢失，fill/edge 仍在）。</summary>
    public const string ReasonGlassDegraded = "glass-degraded";

    /// <summary>原因码：已回退到 fallback 材质（取父面合成）。</summary>
    public const string ReasonMaterialDegraded = "material-degraded";

    /// <summary>
    /// 解析前协商：面能力 + 载体 backdrop 能力 + 材质 backdrop 声明 → alpha 处理与层栈策略。
    /// </summary>
    /// <param name="faceAvailable">该通道是否至少有一个可用的 fill/gradient 图元。</param>
    /// <param name="faceAcceptsAlpha">该通道的实心面图元是否全部接受 alpha 值域（任一受限即视为不可透）。</param>
    /// <param name="carrierCanBackdrop">该通道能否承载 backdrop 图元（决定是否允许完整层栈）。</param>
    /// <param name="declaresBackdrop">材质是否声明了 backdrop 层。</param>
    public static SurfaceTransparencyPlan Negotiate(
        bool faceAvailable, bool faceAcceptsAlpha, bool carrierCanBackdrop, bool declaresBackdrop)
        => new(
            !faceAvailable
                ? SurfaceAlphaHandling.Unavailable
                : faceAcceptsAlpha ? SurfaceAlphaHandling.Preserve : SurfaceAlphaHandling.PrecompositeOpaque,
            carrierCanBackdrop ? SurfaceFaceStrategy.Full : SurfaceFaceStrategy.Graded,
            declaresBackdrop);

    /// <summary>
    /// 解析后裁决：按实际层栈给等级与原因码。
    /// <para>可透（<see cref="SurfaceAlphaHandling.Preserve"/>）的等级只由「声明层栈是否被降级」决定：完整 = L0，保留 fill/edge = L1；回退材质 = L3。</para>
    /// </summary>
    /// <param name="facts">解析前后事实。</param>
    public static SurfaceTransparencyDecision Decide(in SurfaceTransparencyFacts facts)
    {
        var plan = facts.Plan;
        if (plan.Alpha == SurfaceAlphaHandling.Unavailable)
        {
            return new(SurfaceFallbackStep.L5Unsupported, plan.Alpha, plan.Strategy, true, ReasonFaceUnsupported);
        }

        if (!facts.HasSolidFace)
        {
            return new(SurfaceFallbackStep.L5Unsupported, plan.Alpha, plan.Strategy, true, ReasonNoSolidFace);
        }

        // 不可透：宿主预合成成不透明实心面（alpha 已在值域层归一），必须显式记账。
        if (plan.Alpha == SurfaceAlphaHandling.PrecompositeOpaque)
        {
            return new(SurfaceFallbackStep.L2SolidFace, plan.Alpha, plan.Strategy, true, ReasonAlphaOpaqueOnly);
        }

        if (!string.IsNullOrEmpty(facts.FallbackUsed))
        {
            return new(
                SurfaceFallbackStep.L3ParentCompositeFace, plan.Alpha, plan.Strategy, true,
                ReasonMaterialDegraded + ":" + facts.FallbackUsed);
        }

        // 可透且未回退：等级只由「声明层栈是否被降级」决定（保留 fill/edge = L1；完整 = L0）。
        return facts.Degraded
            ? new(SurfaceFallbackStep.L1Emulated, plan.Alpha, plan.Strategy, true, ReasonGlassDegraded)
            : new(SurfaceFallbackStep.L0Full, plan.Alpha, plan.Strategy, false, string.Empty);
    }

    /// <summary>
    /// 值域分类适配（**alpha→不透明域的唯一改写点**）：仅当协商结论为预合成面时把 alpha 归类为不透明域。
    /// </summary>
    /// <param name="classify">原始值域分类（调用方提供，内核不认识颜色语法）。</param>
    /// <param name="plan">解析前协商结果。</param>
    public static Func<string, string?> Classifier(Func<string, string?> classify, in SurfaceTransparencyPlan plan)
        => plan.Alpha != SurfaceAlphaHandling.PrecompositeOpaque
            ? classify
            : value =>
            {
                var domain = classify(value);
                return string.Equals(domain, CapabilityStates.DomainAlpha, StringComparison.Ordinal)
                    ? CapabilityStates.DomainOpaque
                    : domain;
            };
}
