#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 契约裁决（**唯一选层入口**）：全部载体只经此调用 <see cref="SurfaceGlassSpec.Describe"/>。
/// <para>存在意义：此前 <c>SurfaceHostFacts.Glass</c> 与 <c>SurfaceGlassPlan.Negotiate</c> 各调一次选层，
/// 同一事实两个调用点 ⇒ 参数漂移无人发现。收敛后选层调用点 = 1；逐面结论另走
/// <see cref="SurfaceFaceResolutionTable.Build"/>（与窗口级共用 <see cref="SurfaceGlassSpec.TierOf"/> 判定段）。</para>
/// </summary>
public static class SurfaceContractResolver
{
    /// <summary>唯一选层调用（纯函数；同输入必得同输出）。</summary>
    /// <param name="composition">合成能力。</param>
    /// <param name="backdrop">背板帧。</param>
    /// <param name="declared">声明上限（null = 未声明）。</param>
    /// <param name="budget">帧预算（null = 未声明）。</param>
    /// <param name="look">形态声明表（null = 未装配 ⇒ 显式降级）。</param>
    /// <param name="admission">载体准入。</param>
    public static SurfaceGlassSpec ResolveSpec(
        SurfaceCompositionCapability? composition,
        SurfaceTextureFrame? backdrop,
        GlassTier? declared,
        SurfaceFrameBudget? budget,
        SurfaceGlassLookTable? look,
        SurfaceBackdropAdmission admission = SurfaceBackdropAdmission.Unknown)
        => SurfaceGlassSpec.Describe(composition, backdrop, declared, budget, look, admission);

    /// <summary>
    /// 宿主事实快照 → 选层（**唯一映射**）：未声明/未声明预算的解包只发生在本方法。
    /// <para>调用方禁止再把快照拆成 6 个位置参数（拆一次就多一份解包规则，漏一处只表现为静默降档）。</para>
    /// </summary>
    /// <param name="facts">宿主事实快照（已按字段合并）。</param>
    public static SurfaceGlassSpec ResolveSpec(in SurfaceHostFactsSnapshot facts)
        => SurfaceGlassSpec.Describe(
            facts.Composition,
            facts.Backdrop,
            facts.DeclaredTierOrNull,
            facts.DeclaredBudgetOrNull,
            facts.Look,
            facts.Admission);

    /// <summary>宿主事实快照 → 裁决产物（唯一映射）。</summary>
    /// <param name="facts">宿主事实快照。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id。</param>
    /// <param name="faceKey">面键（槽）。</param>
    /// <param name="precompositeOpaque">该通道是否强制预合成不透明（属性通道 = true）。</param>
    public static SurfaceRenderContract Resolve(
        in SurfaceHostFactsSnapshot facts,
        string carrier,
        string channel,
        string faceKey,
        bool precompositeOpaque = false)
    {
        var spec = ResolveSpec(facts);

        return Describe(spec, carrier, channel, faceKey, precompositeOpaque);
    }

    /// <summary>选层结论 → 裁决产物。</summary>
    /// <param name="spec">选层结论。</param>
    /// <param name="carrier">载体 id。</param>
    /// <param name="channel">通道 id。</param>
    /// <param name="faceKey">面键（槽）。</param>
    /// <param name="precompositeOpaque">是否强制预合成不透明。</param>
    public static SurfaceRenderContract Describe(
        SurfaceGlassSpec spec,
        string carrier,
        string channel,
        string faceKey,
        bool precompositeOpaque = false)
    {
        ArgumentNullException.ThrowIfNull(spec);
        // 身份唯一读 SurfaceGlassIdentity（FlatOnly / EmulatedGlass / ProvedGlass），不再用「档位 + SupportsBlur」另判一套。
        var identity = spec.Identity;
        var glass = identity.IsGlass();
        var proved = identity.IsProved();
        var backdrop = !glass
            ? SurfaceBackdropPresentation.None
            : proved ? SurfaceBackdropPresentation.Blurred : SurfaceBackdropPresentation.Emulated;
        var alpha = precompositeOpaque
            ? SurfaceAlphaComposition.PrecompositeOpaque
            : SurfaceAlphaComposition.Preserve;
        // 预合成不透明 ⇒ 不可能是玻璃身份（像素恒 A=255）：与 SurfaceGlassIdentityRules.ForPixels 同一收敛。
        var pixel = !glass
            ? spec.Tier == GlassTier.Unsupported ? SurfaceFacePixel.Unsupported : SurfaceFacePixel.Solid
            : precompositeOpaque
                ? SurfaceFacePixel.Solid
                : proved ? SurfaceFacePixel.Glass : SurfaceFacePixel.EmulatedGlass;

        var steps = string.IsNullOrEmpty(spec.Reason)
            ? Array.Empty<SurfaceClampStepView>()
            : new[] { new SurfaceClampStepView("tier", spec.Tier.ToString(), spec.Tier.ToString()) };
        var trace = new SurfaceContractTrace(carrier ?? string.Empty, channel ?? string.Empty, faceKey ?? string.Empty, "-", steps);

        return new SurfaceRenderContract(
            carrier ?? string.Empty,
            channel ?? string.Empty,
            faceKey ?? string.Empty,
            spec.Tier,
            spec.Tier,
            spec.Reason ?? string.Empty,
            steps,
            spec.SupportsBlur,
            spec.Dispersion,
            spec.Fallback.ToString(),
            backdrop,
            alpha,
            pixel,
            trace);
    }

    // 旧「宿主事实 → 材质计划」两个重载已删除（零生产消费者 + 与聚拢点同事实）：
    // 唯一换算 = SurfaceTierReach.IdsOf，唯一构建 = SurfaceFaceResolutionTable.Build，唯一读取 = FaceResolutions.Of。

    /// <summary>裁决产物 → 面计划（唯一投影；互斥组合由 <see cref="SurfaceFacePlan.Create"/> 拒绝）。</summary>
    /// <param name="slot">槽名。</param>
    /// <param name="contract">裁决产物。</param>
    /// <param name="pixelDecidable">该通道是否允许像素裁决。</param>
    public static SurfaceFacePlan Plan(string slot, SurfaceRenderContract contract, bool pixelDecidable = true)
    {
        ArgumentNullException.ThrowIfNull(contract);
        return SurfaceFacePlan.Create(
            slot,
            contract,
            contract.Backdrop,
            contract.Alpha,
            contract.Pixel,
            pixelDecidable,
            contract.TierReason);
    }
}
