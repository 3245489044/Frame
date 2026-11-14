#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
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
    private static long _sequence;
    private static long _started;
    private static long _composed;
    private static long _skipped;
    private static long _aborted;
    private static readonly long[] Blocked = new long[Enum.GetValues<SurfaceBlockedKind>().Length];
    private static readonly long[] StageComposed = new long[Enum.GetValues<SurfacePaintStage>().Length];

    /// <summary>开一帧（返回帧 id）。</summary>
    public static SurfaceFrameId Begin()
    {
        Interlocked.Increment(ref _started);
        return new SurfaceFrameId(Interlocked.Increment(ref _sequence));
    }

    /// <summary>合成段：完整合成。</summary>
    /// <param name="id">帧 id。</param>
    public static void ComposeComposed(SurfaceFrameId id)
    {
        _ = id;
        Interlocked.Increment(ref _composed);
    }

    /// <summary>合成段：前置闸跳过（输入未变）。</summary>
    /// <param name="id">帧 id。</param>
    public static void ComposeSkipped(SurfaceFrameId id)
    {
        _ = id;
        Interlocked.Increment(ref _skipped);
    }

    /// <summary>合成段：进入但未到任何记账点即退出（异常 / 提前返回）。</summary>
    /// <param name="id">帧 id。</param>
    public static void ComposeAborted(SurfaceFrameId id)
    {
        _ = id;
        Interlocked.Increment(ref _aborted);
    }

    /// <summary>记一次阻断（采集/呈现侧唯一的类别出口）。</summary>
    /// <param name="kind">阻断类别。</param>
    public static void BlockedBy(SurfaceBlockedKind kind)
    {
        var index = (int)kind;
        if (index >= 0 && index < Blocked.Length) Interlocked.Increment(ref Blocked[index]);
    }

    /// <summary>记一次阶段合成（阶段口径与合成账一致）。</summary>
    /// <param name="stage">阶段。</param>
    public static void ComposedStage(SurfacePaintStage stage)
    {
        var index = (int)stage;
        if (index >= 0 && index < StageComposed.Length) Interlocked.Increment(ref StageComposed[index]);
    }

    /// <summary>快照（只读；日志/断言用）。</summary>
    public static SurfaceFrameLedgerFacts Snapshot()
        => new(
            Interlocked.Read(ref _started),
            Interlocked.Read(ref _composed),
            Interlocked.Read(ref _skipped),
            Interlocked.Read(ref _aborted),
            Copy(Blocked));

    /// <summary>恒等式：是否成立（每帧/累计均适用）。</summary>
    public static bool IdentityHolds
    {
        get
        {
            var started = Interlocked.Read(ref _started);
            return started == Interlocked.Read(ref _composed)
                + Interlocked.Read(ref _skipped)
                + Interlocked.Read(ref _aborted);
        }
    }

    /// <summary>某类阻断的累计次数。</summary>
    /// <param name="kind">阻断类别。</param>
    public static long BlockedCount(SurfaceBlockedKind kind)
    {
        var index = (int)kind;
        return index >= 0 && index < Blocked.Length ? Interlocked.Read(ref Blocked[index]) : 0;
    }

    private static IReadOnlyDictionary<SurfaceBlockedKind, long> Copy(long[] source)
    {
        var map = new Dictionary<SurfaceBlockedKind, long>();
        foreach (var kind in Enum.GetValues<SurfaceBlockedKind>())
        {
            var index = (int)kind;
            if (index >= 0 && index < source.Length) map[kind] = Interlocked.Read(ref source[index]);
        }

        return map;
    }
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
    /// <summary>恒等式是否成立。</summary>
    public bool IdentityHolds => Started == Composed + Skipped + Aborted;

    /// <summary>唯一允许升级为「帧源失活」的类别计数。</summary>
    public long NoUiOpportunity => Blocked.TryGetValue(SurfaceBlockedKind.NoUiOpportunity, out var value) ? value : 0;
}
