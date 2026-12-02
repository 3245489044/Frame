#nullable enable

using System;
using System.Globalization;
using MathematicalAlgorithms.Surface;
using Modules.Hardware.Graphics;
using Share.SurfacePaint.Engine;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 缺面卡「缺在哪个环节」的唯一枚举（结构化归因，不再靠聚合计数猜）。
/// <para>分母 = 本帧该产面的卡；继承卡不产面，显式计入
/// <see cref="SurfaceFaceAbsenceCounts.InheritedExcluded"/>。<see cref="Delivered"/> 只用于非缺面卡，
/// 缺面卡的取值必须是其余五项之一；五类之和恒等于缺面卡数。</para>
/// </summary>
public enum SurfaceFaceAbsenceStage
{
    /// <summary>有面（不是缺面）。</summary>
    Delivered = 0,

    /// <summary>本拍未提交渲染：槽节流 / 冷却 / 配额 / 端口或材质前置缺失。</summary>
    NotSubmitted = 1,

    /// <summary>已提交，回读未就绪（含预热、积压）。</summary>
    SubmittedNotRead = 2,

    /// <summary>回读到帧但被拒绝：帧不属于本请求（token / 内容代次不一致）。</summary>
    ReadbackRejected = 3,

    /// <summary>帧已回来但建面失败：解码 / 位图 / 无像素 / 解析。</summary>
    FaceBuildFailed = 4,

    /// <summary>
    /// 槽已禁用且上游环节不可分类（兜底类）。
    /// <para>正常情况下上游环节优先，槽禁用由 <see cref="SurfaceCardFace.AbsenceSlotDisabled"/> 正交携带；
    /// 本类只在没有可判上游原因时使用，避免把节流/回读进度记成「槽能力失败」。</para>
    /// </summary>
    SlotDisabled = 5,
}

/// <summary>一帧缺面的五类计数（与 <see cref="SurfaceFaceAbsenceStage"/> 一一对应）。</summary>
public readonly record struct SurfaceFaceAbsenceCounts(
    int NotSubmitted,
    int SubmittedNotRead,
    int ReadbackRejected,
    int FaceBuildFailed,
    int SlotDisabled)
{
    public static readonly SurfaceFaceAbsenceCounts Empty = default;

    /// <summary>
    /// 缺面卡中「处于已禁用玻璃槽」的卡数（**正交计数**，不参与 <see cref="Total"/>）。
    /// <para>槽禁用是处置事实；五类回答的是上游环节。两者分开后，`slot-paced`/`cooldown`
    /// 与 `frame-not-ready` 的分布不会再被 `slot-disabled` 抹平。</para>
    /// </summary>
    public int SlotDisabledCauses { get; init; }

    /// <summary>
    /// 本帧被排除出缺面分母的继承卡数（**分母说明**，不参与 <see cref="Total"/>）。
    /// <para>继承卡不产面，不是缺面；显式单列后，缺面总数与逐卡归因之和的差 0 可复算。</para>
    /// </summary>
    public int InheritedExcluded { get; init; }

    /// <summary>缺面总数 = 五类之和（结构上恒等于聚合点的缺面卡数，即 <see cref="SurfaceFaceSourceFacts.MissingFaces"/>）。</summary>
    public int Total => NotSubmitted + SubmittedNotRead + ReadbackRejected + FaceBuildFailed + SlotDisabled;

    /// <summary>按环节累加一次（值语义；调用点只做 <c>counts = counts.Add(stage)</c>）。</summary>
    public SurfaceFaceAbsenceCounts Add(SurfaceFaceAbsenceStage stage) => stage switch
    {
        SurfaceFaceAbsenceStage.NotSubmitted => this with { NotSubmitted = NotSubmitted + 1 },
        SurfaceFaceAbsenceStage.SubmittedNotRead => this with { SubmittedNotRead = SubmittedNotRead + 1 },
        SurfaceFaceAbsenceStage.ReadbackRejected => this with { ReadbackRejected = ReadbackRejected + 1 },
        SurfaceFaceAbsenceStage.FaceBuildFailed => this with { FaceBuildFailed = FaceBuildFailed + 1 },
        SurfaceFaceAbsenceStage.SlotDisabled => this with { SlotDisabled = SlotDisabled + 1 },
        _ => this,
    };

    /// <summary>记一次「该缺面卡处于已禁用玻璃槽」（正交计数，不改五类）。</summary>
    public SurfaceFaceAbsenceCounts AddSlotDisabledCause()
        => this with { SlotDisabledCauses = SlotDisabledCauses + 1 };

    /// <summary>记一张被排除出缺面分母的继承卡。</summary>
    public SurfaceFaceAbsenceCounts AddInheritedExcluded()
        => this with { InheritedExcluded = InheritedExcluded + 1 };

    /// <summary>日志值形态（固定顺序；空集也输出，避免「没有字段」被读成「没统计」）。</summary>
    public string Render()
        => string.Create(
            CultureInfo.InvariantCulture,
            $"notSubmitted={NotSubmitted},submittedNotRead={SubmittedNotRead},readbackRejected={ReadbackRejected},buildFailed={FaceBuildFailed},slotDisabled={SlotDisabled},slotDisabledCauses={SlotDisabledCauses},inheritedExcluded={InheritedExcluded}");
}

/// <summary>
/// 缺面环节分类（**唯一实现**）：原因码 + 帧泵 subject 结论 → 五个环节。
/// <para>不新增原因码：<c>ReadbackRejected</c> 由帧泵账本的 <see cref="FrameSubjectVerdict.Mismatched"/>
/// 投影判定，原因串仍保持既有 <c>frame-not-ready</c> 契约。</para>
/// </summary>
public static class SurfaceFaceAbsence
{
    /// <summary>本拍「没有提交渲染」的原因码（参数化码按前缀判定）。</summary>
    public static bool IsNotSubmitted(string? reason)
    {
        if (string.IsNullOrEmpty(reason)) return false;
        if (SurfaceFrameReasonLine.Matches(reason, SurfaceFrameStatusVocabulary.SlotPaced)
            || SurfaceFrameReasonLine.Matches(reason, SurfaceFrameStatusVocabulary.Cooldown)
            || SurfaceFrameReasonLine.Matches(reason, "quota:items")
            || SurfaceFrameReasonLine.Matches(reason, "quota:milliseconds")
            || SurfaceFrameReasonLine.Matches(reason, SurfaceReasonCode.Of(SurfaceReason.PortMissing))
            || SurfaceFrameReasonLine.Matches(reason, SurfaceReasonCode.Of(SurfaceReason.PortNotReady)))
        {
            return true;
        }

        return reason.StartsWith("material-missing:", StringComparison.Ordinal)
               || reason.StartsWith("plan-no-steps:", StringComparison.Ordinal)
               || reason.StartsWith("light-unavailable", StringComparison.Ordinal);
    }

    /// <summary>帧已回来但建面失败的原因码（确定性故障，不是「下一拍再来」）。</summary>
    public static bool IsFaceBuildFailure(string? reason)
    {
        if (string.IsNullOrEmpty(reason)) return true; // 空原因且无面 ⇒ 没有可归因的产物
        return SurfaceFrameReasonLine.Matches(reason, "bitmap-conversion-failed")
               || SurfaceFrameReasonLine.Matches(reason, "no-pixels")
               || SurfaceFrameReasonLine.Matches(reason, SurfaceReasonCode.Of(SurfaceReason.PixelsUnreadable))
               || SurfaceFrameReasonLine.Matches(reason, SurfaceReasonCode.Of(SurfaceReason.ResponseParseError))
               || SurfaceFrameReasonLine.Matches(reason, SurfaceReasonCode.Of(SurfaceReason.ItemOverflow))
               || SurfaceFrameReasonLine.Matches(reason, "engine-frame-missing")
               || SurfaceFrameReasonLine.Matches(reason, SurfaceFrameStatusVocabulary.Failed);
    }

    /// <summary>
    /// 分类一次缺面。优先级：未提交 → 回读被拒 → 建面失败 → 已提交未回读 → 兜底建面失败。
    /// <para>槽禁用由调用方（交付结算）先行覆盖，因为它是比原因码更具体的本拍事实。</para>
    /// </summary>
    public static SurfaceFaceAbsenceStage Classify(string? reason, FrameSubjectVerdict? verdict = null)
    {
        if (IsNotSubmitted(reason)) return SurfaceFaceAbsenceStage.NotSubmitted;
        if (verdict == FrameSubjectVerdict.Mismatched) return SurfaceFaceAbsenceStage.ReadbackRejected;
        if (verdict == FrameSubjectVerdict.Rejected) return SurfaceFaceAbsenceStage.FaceBuildFailed;
        if (IsFaceBuildFailure(reason)) return SurfaceFaceAbsenceStage.FaceBuildFailed;
        if (SurfaceFrameReasonLine.IsTransient(reason)) return SurfaceFaceAbsenceStage.SubmittedNotRead;
        if (verdict is FrameSubjectVerdict.Warming or FrameSubjectVerdict.NotReady)
            return SurfaceFaceAbsenceStage.SubmittedNotRead;
        return SurfaceFaceAbsenceStage.FaceBuildFailed;
    }

    /// <summary>环节的稳定文本码（日志/结构化输出用；与枚举一一对应）。</summary>
    public static string StageCode(SurfaceFaceAbsenceStage stage) => stage switch
    {
        SurfaceFaceAbsenceStage.NotSubmitted => "not-submitted",
        SurfaceFaceAbsenceStage.SubmittedNotRead => "submitted-not-read",
        SurfaceFaceAbsenceStage.ReadbackRejected => "readback-rejected",
        SurfaceFaceAbsenceStage.FaceBuildFailed => "face-build-failed",
        SurfaceFaceAbsenceStage.SlotDisabled => "slot-disabled",
        _ => "delivered",
    };

    /// <summary>缺面集合签名（顺序无关）：卡键 + 环节。用于恢复预算的「是否有新信息」判据。</summary>
    public static ulong SignatureOf(string cardKey, SurfaceFaceAbsenceStage stage)
    {
        ulong hash = 14695981039346656037UL;
        foreach (var ch in cardKey)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }

        hash ^= (ulong)(int)stage + 0x9E3779B97F4A7C15UL;
        return hash == 0 ? 1UL : hash;
    }
}
