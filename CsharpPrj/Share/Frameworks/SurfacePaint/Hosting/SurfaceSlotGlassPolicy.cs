#nullable enable

using System;
using System.Collections.Generic;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 逐槽玻璃裁决 → 本卡玻璃规格（**唯一政策点**）。
/// <para>为什么放在这里：裁决来自契约（Conversation 层），玻璃规格是载体类型（UiBackend），
/// 映射需要同时看见两者；Composer 只做「按槽读取」，不再自带一套 verdict→Opaque 的 if。</para>
/// <para>四条非 Glass 裁决各有落地码（不压成一个码），与 <c>SurfaceReasonCode</c> 词表同源。</para>
/// </summary>
public static class SurfaceSlotGlassPolicy
{
    /// <summary>该槽的契约裁决（未判定 ⇒ null：不据此否决）。</summary>
    /// <param name="contract">契约求值结果（可空）。</param>
    /// <param name="slot">材质槽。</param>
    public static SurfaceGlassVerdict? VerdictOf(SurfaceCapabilityContract? contract, string slot)
    {
        if (contract is null) return null;
        foreach (var verdict in contract.SlotVerdicts)
        {
            if (!string.Equals(verdict.Slot, slot, StringComparison.Ordinal)) continue;
            return verdict.Verdict;
        }

        return null;
    }

    /// <summary>窗口级规格 × 该槽裁决 → 本卡规格（Glass / 未判定 ⇒ 窗口规格原样）。</summary>
    /// <param name="window">窗口级玻璃规格。</param>
    /// <param name="verdict">本槽裁决（可空）。</param>
    /// <param name="slot">材质槽（落地码要带槽名）。</param>
    public static SurfaceGlassSpec GlassOf(SurfaceGlassSpec window, SurfaceGlassVerdict? verdict, string slot)
        => verdict is { } value && value != SurfaceGlassVerdict.Glass
            ? SurfaceGlassSpec.Opaque with { Reason = ReasonOf(value, slot) }
            : window;

    /// <summary>
    /// 该裁决是否参与帧级玻璃聚合：<see cref="SurfaceGlassVerdict.NonGlass"/> 是「本槽不是玻璃面」的
    /// 分类结论，不是「本帧被降档」的证据；未判定（null）参与（不被静默排除）。
    /// </summary>
    /// <param name="verdict">本槽裁决（可空）。</param>
    public static bool ParticipatesInFrameGlass(SurfaceGlassVerdict? verdict)
        => verdict is null || verdict != SurfaceGlassVerdict.NonGlass;

    /// <summary>非 Glass 裁决 → 落地码（按裁决选码，不把四种原因压成一个码）。</summary>
    private static string ReasonOf(SurfaceGlassVerdict verdict, string slot) => verdict switch
    {
        SurfaceGlassVerdict.NonGlass => SurfaceReasonCode.SlotNotGlass(slot),
        SurfaceGlassVerdict.CarrierUnmet => SurfaceReasonCode.CarrierUnmet(SurfaceReasonCode.CapabilityBackdrop),
        SurfaceGlassVerdict.NotDelivered => SurfaceReasonCode.Of(SurfaceReason.DeclaredNotDelivered),
        SurfaceGlassVerdict.Undeclared => SurfaceReasonCode.Of(SurfaceReason.ConsumedNotDeclared),
        _ => SurfaceReasonCode.SlotNotGlass(slot),
    };
}
