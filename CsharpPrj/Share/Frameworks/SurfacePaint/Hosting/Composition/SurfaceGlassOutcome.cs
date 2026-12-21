#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>逐槽玻璃结论（声明、通道、背板门、兑现光学、关闭原因同一份结果）。</summary>
/// <param name="Slot">材质槽名。</param>
/// <param name="Tier">该槽本拍生效规格的档位。</param>
/// <param name="Channel">本帧实际出像素的通道（<c>cpu</c> | <c>engine</c>）。</param>
/// <param name="Backdrop">该槽是否消耗背板像素。</param>
/// <param name="Optics">该槽在该通道上兑现的光学项文本（<c>none</c> / <c>unknown</c> / <c>blur+…</c>）。</param>
/// <param name="Fidelity">该槽兑现等级（由本次唯一结论求值派生，下游只读投影）。</param>
/// <param name="Reason">该槽关闭或降级原因（已令牌化；backdrop=on 时为空）。</param>
/// <param name="Compute">该槽算路（通道文本对应的枚举）。</param>
internal readonly record struct SurfaceGlassSlotOutcome(
    string Slot,
    GlassTier Tier,
    string Channel,
    bool Backdrop,
    string Optics,
    string Fidelity,
    string Reason,
    SurfaceGlassCompute Compute);

/// <summary>
/// 本帧玻璃结论的**唯一对象**（C3）：声明档、窗口背板门、兑现视图、兑现等级、逐槽结论与原因
/// 全部在一次求值内派生；日志、健康面、验收与诊断只读本对象投影，不得各自重算。
/// <para>为什么必须收在一处：此前同帧的 <c>glass</c> / <c>glassRealized</c> / <c>glassFidelity</c> /
/// <c>glassSlots</c> / <c>glassBackdrop</c> / <c>blur</c> 由 Observation、Snapshot、Delivery 各自派生，
/// 已出现同帧 <c>glass=T2</c> 与 <c>optics=none</c>、<c>blur=false</c> 并存的误读；新增光学项或降级原因时
/// 还必须同步修改多个写点。</para>
/// </summary>
internal sealed class SurfaceGlassOutcome
{
    private SurfaceGlassOutcome(
        GlassTier frameTier,
        string frameReason,
        SurfaceGlassSpec frameSpec,
        SurfaceGlassBackdropFacts windowBackdrop,
        string realized,
        string fidelity,
        bool blur,
        IReadOnlyList<SurfaceGlassSlotOutcome> slots,
        string slotsText,
        int onSlots,
        int offSlots,
        string offReasons,
        string backdropText)
    {
        FrameTier = frameTier;
        FrameReason = frameReason;
        FrameSpec = frameSpec;
        WindowBackdrop = windowBackdrop;
        Realized = realized;
        Fidelity = fidelity;
        Blur = blur;
        Slots = slots;
        SlotsText = slotsText;
        OnSlots = onSlots;
        OffSlots = offSlots;
        OffReasons = offReasons;
        BackdropText = backdropText;
    }

    /// <summary>本帧声明档（逐槽最严一档）。</summary>
    public GlassTier FrameTier { get; }

    /// <summary>本帧声明原因（与 <see cref="FrameTier"/> 同源）。</summary>
    public string FrameReason { get; }

    /// <summary>本帧代表规格（诊断/无槽上下文）。</summary>
    public SurfaceGlassSpec FrameSpec { get; }

    /// <summary>窗口级背板门三事实（唯一否决点）。</summary>
    public SurfaceGlassBackdropFacts WindowBackdrop { get; }

    /// <summary>兑现视图（<c>T2/engine/optics=blur</c> 形态）。</summary>
    public string Realized { get; }

    /// <summary>兑现等级（<c>exact</c> / <c>emulated</c> / <c>opaque</c> / <c>none</c> / <c>unknown</c>）。</summary>
    public string Fidelity { get; }

    /// <summary>窗口声明是否支持模糊（能力轴，不随逐卡钳制改变）。</summary>
    public bool Blur { get; }

    /// <summary>逐槽结论（空集合 = 无产面槽）。</summary>
    public IReadOnlyList<SurfaceGlassSlotOutcome> Slots { get; }

    /// <summary>逐槽结论机器串（<c>slot:T2/engine/backdrop=on/…</c>；<c>;</c> 连接）。</summary>
    public string SlotsText { get; }

    /// <summary>开启背板的槽数。</summary>
    public int OnSlots { get; }

    /// <summary>关闭背板的槽数。</summary>
    public int OffSlots { get; }

    /// <summary>关闭原因计数串（<c>reason:n;reason:n</c> 或 <c>-</c>）。</summary>
    public string OffReasons { get; }

    /// <summary>窗口级背板三事实机器串（<c>glass=…,needs=…</c>）。</summary>
    public string BackdropText { get; }

    /// <summary>本帧玻璃结论的唯一求值点。</summary>
    public static SurfaceGlassOutcome Compute(
        SurfaceFrameCompositionPlan plan,
        IReadOnlyList<SurfaceCardGeometry> ordered,
        SurfaceGatherFrame gather,
        IReadOnlyDictionary<string, SurfaceGlassSpec> overrides,
        SurfaceBackendKind backendKind,
        int renderableCards,
        int missingFaces)
    {
        var frameSpec = plan.FrameSpec;
        var needsBackdrop = plan.WindowBackdrop.NeedsBackdropPixels;
        var realized = DecideRealized(
            frameSpec.Tier, frameSpec, backendKind, renderableCards, missingFaces, needsBackdrop);
        var fidelity = DecideFidelity(
            frameSpec.Tier, frameSpec, backendKind, renderableCards, missingFaces, needsBackdrop);
        var blur = plan.WindowSpec.SupportsBlur;
        var backdropText = DescribeWindowBackdrop(plan.WindowBackdrop, plan.WindowSpec);
        var (slots, slotsText, onSlots, offSlots, offReasons) =
            BuildSlots(plan, ordered, gather, overrides, backendKind);
        var outcome = new SurfaceGlassOutcome(
            frameSpec.Tier, plan.Reason, frameSpec, plan.WindowBackdrop,
            realized, fidelity, blur, slots, slotsText, onSlots, offSlots, offReasons, backdropText);
        EnsureConsistent(outcome);
        return outcome;
    }

    /// <summary>同帧结论一致性断言：exact 不得与光学降级/未知光学并存。</summary>
    private static void EnsureConsistent(SurfaceGlassOutcome outcome)
    {
        if (string.Equals(outcome.Fidelity, SurfaceGlassFidelityText.Exact, StringComparison.Ordinal))
        {
            if (outcome.FrameSpec.Ledger.OpticsDegraded
                || outcome.FrameReason.Contains(
                    SurfaceReasonCode.Of(SurfaceReason.OpticsDegraded), StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "surface-glass-outcome-inconsistent: fidelity=exact ∧ OpticsDegraded");
        }

        if (outcome.OnSlots + outcome.OffSlots != outcome.Slots.Count)
            throw new InvalidOperationException(
                "surface-glass-outcome-inconsistent: slot counts do not add up");

        foreach (var slot in outcome.Slots)
        {
            if (!string.Equals(slot.Fidelity, SurfaceGlassFidelityText.Exact, StringComparison.Ordinal))
                continue;
            if (!slot.Backdrop
                || string.Equals(slot.Optics, SurfaceGlassDeliveryView.OpticsNone, StringComparison.Ordinal)
                || string.Equals(slot.Optics, SurfaceGlassDeliveryView.OpticsUnknown, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "surface-glass-outcome-inconsistent: fidelity=exact with unusable slot optics");
        }
    }

    /// <summary>本帧兑现视图（<c>T2/cpu/optics=blur</c> 一类机器可读名；仅由 <see cref="Compute"/> 调用）。</summary>
    private static string DecideRealized(
        GlassTier tier, SurfaceGlassSpec? spec, SurfaceBackendKind backendKind,
        int renderableCards, int missingFaces, bool backdropPixelsWanted)
    {
        var compute = SurfaceGlassDeliveryView.ComputeNone;
        var pixelCards = Math.Max(0, renderableCards - missingFaces);
        if (pixelCards > 0)
        {
            compute = backendKind == SurfaceBackendKind.Cpu
                ? SurfaceGlassDeliveryView.ComputeCpu
                : SurfaceGlassDeliveryView.ComputeEngine;
        }

        var optics = !backdropPixelsWanted
            ? SurfaceGlassDeliveryView.OpticsNone
            : DeliveredFeaturesOf(spec, compute) is { } delivered
                ? SurfaceGlassDeliveryView.OpticsTextOf(delivered)
                : SurfaceGlassDeliveryView.OpticsUnknown;
        return SurfaceGlassDeliveryView.FormatName(tier, compute, optics);
    }

    /// <summary>
    /// 本帧玻璃兑现等级（**单一词**）：判据顺序 = 有没有面 → 窗口要不要背板像素 → 是不是玻璃 →
    /// 有没有交付表 → 兑现了多少。仅由 <see cref="Compute"/> 调用，下游只读本对象投影。
    /// </summary>
    private static string DecideFidelity(
        GlassTier tier, SurfaceGlassSpec? spec, SurfaceBackendKind backendKind,
        int renderableCards, int missingFaces, bool backdropPixelsWanted)
    {
        var pixelCards = Math.Max(0, renderableCards - missingFaces);
        if (pixelCards <= 0) return SurfaceGlassFidelityText.None;

        // 设计不透明与降级分开：FlatOnly = 本材质/本档不声称玻璃（不透明是预期结果）；
        // 其余分支才可能是「声称玻璃但本帧未交付光学」的降级。
        if (spec is null || !spec.Identity.IsGlass()) return SurfaceGlassFidelityText.DesignOpaque;
        if (!backdropPixelsWanted) return SurfaceGlassFidelityText.Opaque;
        if (tier == GlassTier.Unsupported) return SurfaceGlassFidelityText.Opaque;

        var compute = backendKind == SurfaceBackendKind.Cpu ? SurfaceGlassCompute.Cpu : SurfaceGlassCompute.Engine;
        var view = spec.DeliveryOf(compute);
        if (view is null) return SurfaceGlassFidelityText.Unknown;
        if (view.Delivered.Count == 0) return SurfaceGlassFidelityText.Opaque;
        // 光学项已被内容态/算路摘除（glass-optics-degraded:*）⇒ 兑现等级必须是 emulated：
        // 不得出现同帧 glassReason=glass-optics-degraded 与 glassFidelity=exact 的语义冲突。
        if (spec.Ledger.OpticsDegraded) return SurfaceGlassFidelityText.Emulated;
        return view.Missing.Count == 0 ? SurfaceGlassFidelityText.Exact : SurfaceGlassFidelityText.Emulated;
    }

    /// <summary>逐槽规格：本拍运行期覆盖优先，其次声明计划。</summary>
    public static SurfaceGlassSpec SpecForSlot(
        SurfaceFrameCompositionPlan plan, string slot, IReadOnlyDictionary<string, SurfaceGlassSpec> overrides)
        => overrides.TryGetValue(slot, out var spec) ? spec : plan.SpecFor(slot);

    /// <summary>
    /// 验收逐卡兑现等级投影（不重新求值）：读取本帧唯一结论里的槽级等级；
    /// 该卡未交付像素 ⇒ <c>none</c>（与槽级成败分离，卡片缺面仍是显式事实）。
    /// </summary>
    /// <param name="slot">材质槽名。</param>
    /// <param name="delivered">该卡是否交付了像素面。</param>
    public string FidelityForCard(string slot, bool delivered)
    {
        if (!delivered) return SurfaceGlassFidelityText.None;
        foreach (var outcome in Slots)
        {
            if (string.Equals(outcome.Slot, slot, StringComparison.Ordinal))
                return outcome.Fidelity;
        }

        return SurfaceGlassFidelityText.None;
    }

    /// <summary>该算路兑现的光学项（缺表/无算路 ⇒ null = 未判定）。</summary>
    public static IReadOnlyList<SurfaceGlassFeature>? DeliveredFeaturesOf(SurfaceGlassSpec? spec, string compute)
    {
        if (spec is null || string.Equals(compute, SurfaceGlassDeliveryView.ComputeNone, StringComparison.Ordinal))
            return null;

        var cpu = spec.DeliveryOf(SurfaceGlassCompute.Cpu);
        var engine = spec.DeliveryOf(SurfaceGlassCompute.Engine);
        return compute switch
        {
            SurfaceGlassDeliveryView.ComputeCpu => cpu?.Delivered,
            SurfaceGlassDeliveryView.ComputeEngine => engine?.Delivered,
            SurfaceGlassDeliveryView.ComputeMixed => IntersectDelivered(cpu?.Delivered, engine?.Delivered),
            _ => null,
        };
    }

    private static (
        IReadOnlyList<SurfaceGlassSlotOutcome> Slots,
        string Text,
        int OnSlots,
        int OffSlots,
        string OffReasons) BuildSlots(
        SurfaceFrameCompositionPlan plan,
        IReadOnlyList<SurfaceCardGeometry> ordered,
        SurfaceGatherFrame gather,
        IReadOnlyDictionary<string, SurfaceGlassSpec> overrides,
        SurfaceBackendKind backend)
    {
        var slotNames = SurfaceFrameCompositionPlan.PaintedSlotsOf(gather, ordered);
        if (slotNames.Count == 0)
            return (Array.Empty<SurfaceGlassSlotOutcome>(), "-", 0, 0, "-");

        var compute = backend == SurfaceBackendKind.Cpu ? SurfaceGlassCompute.Cpu : SurfaceGlassCompute.Engine;
        var channel = backend == SurfaceBackendKind.Cpu
            ? SurfaceGlassDeliveryView.ComputeCpu
            : SurfaceGlassDeliveryView.ComputeEngine;

        var slots = new List<SurfaceGlassSlotOutcome>(slotNames.Count);
        var builder = new StringBuilder();
        var offReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        var offReasonOrder = new List<string>();
        var onSlots = 0;
        var offSlots = 0;
        foreach (var slot in slotNames)
        {
            var spec = SpecForSlot(plan, slot, overrides);
            if (builder.Length > 0) builder.Append(';');
            builder.Append(slot).Append(':').Append(SurfaceGlassDeliveryView.TierToken(spec.Tier))
                .Append('/').Append(channel);
            if (!spec.EmitsBackdrop)
            {
                var reason = SanitizeSlotReason(spec.Reason);
                offSlots++;
                if (!offReasons.TryGetValue(reason, out var count)) offReasonOrder.Add(reason);
                offReasons[reason] = count + 1;
                builder.Append("/backdrop=off/optics=").Append(SurfaceGlassDeliveryView.OpticsNone)
                    .Append("/reason=").Append(reason);
                slots.Add(new SurfaceGlassSlotOutcome(
                    slot, spec.Tier, channel, false, SurfaceGlassDeliveryView.OpticsNone,
                    DecideFidelity(spec.Tier, spec, backend, 1, 0, false), reason, compute));
                continue;
            }

            onSlots++;
            var delivered = spec.DeliveryOf(compute)?.Delivered;
            var optics = delivered is null
                ? SurfaceGlassDeliveryView.OpticsUnknown
                : SurfaceGlassDeliveryView.OpticsTextOf(delivered);
            builder.Append("/backdrop=on/optics=").Append(optics);
            slots.Add(new SurfaceGlassSlotOutcome(
                slot, spec.Tier, channel, true, optics,
                DecideFidelity(spec.Tier, spec, backend, 1, 0, true), string.Empty, compute));
        }

        var reasons = new StringBuilder();
        foreach (var reason in offReasonOrder)
        {
            if (reasons.Length > 0) reasons.Append(';');
            reasons.Append(reason).Append(':').Append(offReasons[reason].ToString(CultureInfo.InvariantCulture));
        }

        return (
            slots,
            builder.ToString(),
            onSlots,
            offSlots,
            reasons.Length == 0 ? "-" : reasons.ToString());
    }

    private static string DescribeWindowBackdrop(SurfaceGlassBackdropFacts facts, SurfaceGlassSpec window)
    {
        var stripped = SurfaceGlassDeliveryView.OpticsTextOf(facts.Stripped);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"glass={(facts.IsGlass ? 1 : 0)},needs={(facts.NeedsBackdropPixels ? 1 : 0)},optics={(facts.HasBackdropOptics ? 1 : 0)},suppressed={(window.BackdropSuppressed ? 1 : 0)},stripped={stripped}");
    }

    /// <summary>槽原因令牌化：<c>glassSlots</c> 以 <c>;</c> 分段、<c>:</c> 分槽名与内容，原因值不得携带这些分隔符。</summary>
    private static string SanitizeSlotReason(string reason)
    {
        if (string.IsNullOrEmpty(reason)) return "-";
        var builder = new StringBuilder(reason.Length);
        foreach (var ch in reason)
            builder.Append(ch is ';' or ':' or '/' or ',' or '|' or ' ' ? '_' : ch);
        return builder.ToString();
    }

    private static IReadOnlyList<SurfaceGlassFeature>? IntersectDelivered(
        IReadOnlyList<SurfaceGlassFeature>? left, IReadOnlyList<SurfaceGlassFeature>? right)
    {
        if (left is null || right is null) return null;
        var list = new List<SurfaceGlassFeature>(left.Count);
        for (var i = 0; i < left.Count; i++)
        {
            if (ContainsFeature(right, left[i])) list.Add(left[i]);
        }

        return list;
    }

    private static bool ContainsFeature(IReadOnlyList<SurfaceGlassFeature> features, SurfaceGlassFeature feature)
    {
        for (var i = 0; i < features.Count; i++)
        {
            if (features[i] == feature) return true;
        }

        return false;
    }
}
