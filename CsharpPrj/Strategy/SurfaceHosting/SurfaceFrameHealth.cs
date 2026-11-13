#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Modules.Threading.Orchestration;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 窗口帧健康读数（启动报告/诊断用，只写不参与渲染决策）：把「有没有合成帧」「会话是否打开」
/// 「最近一次不可用原因」收敛为一处可读事实，避免只能从日志里数 <c>surface-frame-module-unavailable</c>。
/// <para><b>健康事实的唯一读出面</b>：<see cref="Snapshot"/> 是本工程与载体共用的**唯一**快照入口；
/// 载体侧的明细计数（采集/交付/指针）经 <see cref="RegisterDetail"/> 注册一次后并入同一快照，
/// 不再各自另立 <c>Snapshot()</c>（<c>DimensionReductionGate</c> |L|=1）。</para>
/// <para>crit:micro —— 快照里的计数全是 micro 统计，不得充当「渲染正确/帧可用」的放行依据
/// （<c>AX.MacroMicroSeparation</c>）；像素正确性只能由探针/金样判定。</para>
/// </summary>
public static class SurfaceFrameHealth
{
    private static long _composedFrames;
    private static string? _sessionView;
    private static string? _lastBlockedReason;
    private static Func<IReadOnlyDictionary<string, object?>>? _detail;
    private static int _detailRegistered;

    // 合成未发生的分出口账（**唯一写入者** = SurfaceFrameRefreshRenderer 的 Compose 出口）。
    // 存在理由：车道把票判成 Superseded/Dropped/Rejected/... 时渲染器原本直接 Unchanged 返回，
    // 既不落日志也不计数 ⇒ 「一拍没合成」在健康面完全不可见（AX.NoSilentOutlet 的静默省略）。
    private static long _composeSuperseded;
    private static long _composeDropped;
    private static long _composeRejected;
    private static long _composeCanceled;
    private static long _composeTimedOut;
    private static long _composeFaulted;
    private static long _composeQueueMicros = -1; // 最近一次未合成出口的排队等待（-1 = 尚未发生）

    /// <summary>累计合成帧数（每拍成功调用合成器即 +1，含内容未变化的拍）。crit:micro</summary>
    public static long ComposedFrames => Interlocked.Read(ref _composedFrames);

    /// <summary>最近一次未合成出口的排队耗时（毫秒；-1 = 尚无未合成出口）。crit:micro</summary>
    private static double LastComposeQueueMs
        => Interlocked.Read(ref _composeQueueMicros) < 0
            ? -1d
            : Interlocked.Read(ref _composeQueueMicros) / 1000.0;

    /// <summary>
    /// 记一次「本拍未合成」的车道出口（**唯一写者**）。
    /// <para>按 <see cref="WorkOutcome"/> 分账而不是只记一个总数：取代/丢弃/拒绝/取消/超时/故障的处置方向完全不同
    /// （取代=有更新的票会跑；丢弃=队列策略；拒绝=准入/容量；取消=外部让位；超时=单个执行体太慢；故障=代码缺陷）。</para>
    /// </summary>
    /// <param name="outcome">车道结果分类。</param>
    /// <param name="queueMs">该票在车道里的排队耗时（毫秒；未知传 0）。</param>
    internal static void RecordComposeExit(WorkOutcome outcome, double queueMs)
    {
        switch (outcome)
        {
            case WorkOutcome.Superseded: Interlocked.Increment(ref _composeSuperseded); break;
            case WorkOutcome.Dropped: Interlocked.Increment(ref _composeDropped); break;
            case WorkOutcome.Rejected: Interlocked.Increment(ref _composeRejected); break;
            case WorkOutcome.Cancelled: Interlocked.Increment(ref _composeCanceled); break;
            case WorkOutcome.TimedOut: Interlocked.Increment(ref _composeTimedOut); break;
            case WorkOutcome.Faulted: Interlocked.Increment(ref _composeFaulted); break;
            default: return; // Completed 归 RecordComposed，不在此账
        }

        Interlocked.Exchange(ref _composeQueueMicros, (long)Math.Round(Math.Max(0d, queueMs) * 1000.0));
    }

    /// <summary>当前已打开的帧会话视图键（null ⇒ 尚未打开）。</summary>
    public static string? SessionView => Volatile.Read(ref _sessionView);

    /// <summary>最近一次不可用原因（会话打开后清空）。</summary>
    public static string? LastBlockedReason => Volatile.Read(ref _lastBlockedReason);

    /// <summary>
    /// 记一次「合成器确实成功返回」（**写入点在合成工作体内**，不是调用方等待处）。
    /// <para>写在调用方会让「合成已完成但调用方已被取代/取消」的拍不计入，使本数在车道抖动时永远读 0；
    /// 写在合成体内 ⇒ 本数是「合成本身发生过」的结构事实，与票是否被交付解耦。</para>
    /// </summary>
    internal static void RecordComposed() => Interlocked.Increment(ref _composedFrames);

    internal static void RecordSessionOpen(string view)
    {
        Volatile.Write(ref _sessionView, view);
        Volatile.Write(ref _lastBlockedReason, null);
    }

    /// <summary>
    /// 记录「最近一次失败原因」（覆盖写，不累计）。
    /// <para>public 而非 internal：调用方 <c>FrontEndDriven/Hosting/WinForms/Paint/SurfaceRefreshHost.cs</c>
    /// 与本程序集不同，internal 成员不会出现在引用程序集的成员表里（表现为 CS0117「未包含定义」）。</para>
    /// </summary>
    public static void RecordBlocked(string reason) => Volatile.Write(ref _lastBlockedReason, reason);

    /// <summary>本拍成功拿到输入/合成 ⇒ 清空阻塞原因（阻塞原因只描述「最近一次」，不是累计）。</summary>
    public static void ClearBlocked() => Volatile.Write(ref _lastBlockedReason, null);

    /// <summary>
    /// 注册载体侧明细贡献者（装配期一次；重复注册只保留第一份，避免多份账本混入同一快照）。
    /// </summary>
    /// <param name="detail">返回「字段名 → 值」的明细（键不得与健康三事实重名；返回 null 值照原样并入）。</param>
    public static void RegisterDetail(Func<IReadOnlyDictionary<string, object?>> detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        if (Interlocked.Exchange(ref _detailRegistered, 1) != 0) return;
        Volatile.Write(ref _detail, detail);
    }

    /// <summary>
    /// 单一健康快照（启动报告/诊断落一条可检索事实）。
    /// <para>字段 = 健康三事实 + 已注册的载体明细。返回可变字典而非匿名类型：跨程序集没有匿名类型，
    /// 且键集合可被读点按名取值（可复算）。</para>
    /// </summary>
    public static IReadOnlyDictionary<string, object?> Snapshot()
    {
        var snapshot = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["composedFrames"] = ComposedFrames,
            ["sessionView"] = SessionView,
            ["lastBlockedReason"] = LastBlockedReason,
            // 合成未发生的分出口账：0 才是「没发生」，非 0 即「本窗口确实被这条出口挡过」。
            ["composeSuperseded"] = Interlocked.Read(ref _composeSuperseded),
            ["composeDropped"] = Interlocked.Read(ref _composeDropped),
            ["composeRejected"] = Interlocked.Read(ref _composeRejected),
            ["composeCanceled"] = Interlocked.Read(ref _composeCanceled),
            ["composeTimedOut"] = Interlocked.Read(ref _composeTimedOut),
            ["composeFaulted"] = Interlocked.Read(ref _composeFaulted),
            ["composeQueueMs"] = LastComposeQueueMs,
        };

        var detail = Volatile.Read(ref _detail);
        if (detail is null) return snapshot;

        foreach (var pair in detail())
        {
            // 健康三事实是唯一真源：明细不得覆盖同名键（覆盖 = 第二账本）。
            if (!snapshot.ContainsKey(pair.Key)) snapshot[pair.Key] = pair.Value;
        }

        return snapshot;
    }
}
