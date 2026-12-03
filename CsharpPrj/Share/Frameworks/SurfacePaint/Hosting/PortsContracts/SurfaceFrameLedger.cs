#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Modules.Frameworks.Frame;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 三段账（采集 / 合成 / 呈现）：**帧的活性可判**，取代单字段 <c>lastBlockedReason</c>。
/// <para>不变式：<c>Started == Composed + Skipped + Aborted</c>（合成段），`Started` 由 <see cref="Begin"/> 自增、
/// 出口由 <see cref="SurfaceComposeTicket"/> 的三条路径兜底。任一帧同一段最多记一次（重复记 = 红）。</para>
/// <para>阻断类别单列计数：只有 <see cref="SurfaceBlockedKind.NoUiOpportunity"/> 允许升级为「帧源失活」；
/// 排队（<see cref="SurfaceBlockedKind.QueueWait"/>）与执行超时（<see cref="SurfaceBlockedKind.ExecTime"/>）不升级 ——
/// 这条判据把「UI 忙」与「源死」在数据结构上分开。</para>
/// </summary>
public static class SurfaceFrameLedger
{
    // 账本实体已上移帧原语内核（Modules.Frameworks.Frame）：本类只做「域枚举 → 下标」映射与快照投影，
    // 不再持有任何计数器（否则同一事实两个写者，恒等式无法外部复核）。

    /// <summary>开一帧（返回帧 id）。</summary>
    public static SurfaceFrameId Begin() => new(FrameLedger.Begin().Value);

    /// <summary>合成段：完整合成。</summary>
    /// <param name="id">帧 id。</param>
    public static void ComposeComposed(SurfaceFrameId id) => FrameLedger.Composed(new FrameId(id.Value));

    /// <summary>合成段：前置闸跳过（输入未变）。</summary>
    /// <param name="id">帧 id。</param>
    public static void ComposeSkipped(SurfaceFrameId id) => FrameLedger.Skipped(new FrameId(id.Value));

    /// <summary>合成段：进入但未到任何记账点即退出（异常 / 提前返回）。</summary>
    /// <param name="id">帧 id。</param>
    public static void ComposeAborted(SurfaceFrameId id) => FrameLedger.Aborted(new FrameId(id.Value));

    /// <summary>记一次阻断（采集/呈现侧唯一的类别出口；下标 = 本域枚举值）。</summary>
    /// <param name="kind">阻断类别。</param>
    public static void BlockedBy(SurfaceBlockedKind kind) => FrameLedger.BlockedBy((int)kind);

    /// <summary>记一次阶段合成（阶段口径与合成账一致）。</summary>
    /// <param name="stage">阶段。</param>
    public static void ComposedStage(SurfacePaintStage stage) => FrameLedger.StageComposed((int)stage);

    /// <summary>快照（只读；日志/断言用）。</summary>
    public static SurfaceFrameLedgerFacts Snapshot()
    {
        var facts = FrameLedger.Snapshot();
        var blocked = new Dictionary<SurfaceBlockedKind, long>();
        foreach (var kind in Enum.GetValues<SurfaceBlockedKind>())
        {
            blocked[kind] = facts.BlockedAt((int)kind);
        }

        return new SurfaceFrameLedgerFacts(
            facts.Started, facts.Composed, facts.Skipped, facts.Aborted, blocked);
    }

    /// <summary>恒等式：是否成立（每帧/累计均适用）。</summary>
    public static bool IdentityHolds => FrameLedger.IdentityHolds;

    /// <summary>某类阻断的累计次数。</summary>
    /// <param name="kind">阻断类别。</param>
    public static long BlockedCount(SurfaceBlockedKind kind) => FrameLedger.BlockedCount((int)kind);
}

/// <summary>三段账快照。</summary>
/// <param name="Started">开帧次数。</param>
/// <param name="Composed">完整合成次数。</param>
/// <param name="Skipped">前置闸跳过次数。</param>
/// <param name="Aborted">未记账即退出次数。</param>
/// <param name="Blocked">阻断类别分布。</param>
public sealed record SurfaceFrameLedgerFacts(
    long Started,
    long Composed,
    long Skipped,
    long Aborted,
    IReadOnlyDictionary<SurfaceBlockedKind, long> Blocked)
{
    /// <summary>恒等式是否成立（转发帧原语内核的判定，不重算）。</summary>
    public bool IdentityHolds => FrameLedger.IdentityHolds;

    /// <summary>唯一允许升级为「帧源失活」的类别计数。</summary>
    public long NoUiOpportunity => Blocked.TryGetValue(SurfaceBlockedKind.NoUiOpportunity, out var value) ? value : 0;
}
