using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading;

namespace Modules.Concurrency.Settlement;

/// <summary>
/// 调用取消原因（**受控词表**）——决定租约取消后的归属，而不是只留一个「已取消」。
/// <para>框架只定义值与归属口径；「哪个原因适用」由宿主在结算时给出（<see cref="CallSettlementOptions.CancelReason"/>）。</para>
/// </summary>
public enum CallCancelReason
{
    /// <summary>未声明原因（等价于结算时的缺省原因）。</summary>
    Unspecified = 0,

    /// <summary>本轮超时：轮令牌已取消，结算边界据此排空并归责。</summary>
    RoundTimedOut,

    /// <summary>作用域（run）被外部取消。</summary>
    RunCanceled,

    /// <summary>作用域预算到期（宿主侧 deadline）。</summary>
    DeadlineExceeded,

    /// <summary>调用方取消（调用点令牌，非轮/作用域预算）——与「提供方错误」分离。</summary>
    CallerCanceled,

    /// <summary>轮已结束但调用仍在飞（含「轮已结算 + 调用在飞」被拒绝跨轮）。</summary>
    Superseded,
}

/// <summary>调用终态类别（**受控词表**；<see cref="InFlight"/> 不是终态）。</summary>
public enum CallOutcomeKind
{
    /// <summary>仍在对端执行（含「已请求取消但尚未返回」）。</summary>
    InFlight = 0,

    /// <summary>正常返回。</summary>
    Completed,

    /// <summary>按令牌取消后返回。</summary>
    Canceled,

    /// <summary>超时。</summary>
    TimedOut,

    /// <summary>对端故障 / 协议错误。</summary>
    Failed,

    /// <summary>**被抛弃**：已不可等待，执行体/进程被剥离，归属由结算报告承担。</summary>
    Abandoned,
}

/// <summary>调用故障类别（受控词表；新增类别必须同时给出归属动作）。</summary>
public enum CallFailureKind
{
    /// <summary>未归类内部故障。</summary>
    Internal = 0,

    /// <summary>明确取消（令牌驱动）。</summary>
    Canceled,

    /// <summary>绝对超时 / 轮超时。</summary>
    DeadlineExceeded,

    /// <summary>静默超时（有进程、无任何推进证据）。</summary>
    IdleHung,

    /// <summary>首字节超时。</summary>
    NoFirstByte,

    /// <summary>轮题被掐断（传输已断但执行体未收敛）。</summary>
    TransportClosed,

    /// <summary>协议错误（非法帧 / 非法 JSON）。</summary>
    Protocol,

    /// <summary>对端（provider / daemon）错误。</summary>
    ProviderError,

    /// <summary>被抛弃（结算后仍无归属的调用）。</summary>
    Abandoned,
}

/// <summary>
/// 调用身份与约束（**跨层单一形态**）——调用发起方构造，租约与结算报告原样携带。
/// <para><see cref="RunId"/> / <see cref="Round"/> 是宿主作用域键与迭代序号，框架**不解释**其词表（不认业务终态）。</para>
/// </summary>
/// <param name="CallId">调用键（跨层稳定；日志/结算/查询共用）。</param>
/// <param name="Kind">调用种类（llm / tool / mcp / fold / loopback …；由调用方给定，不在此枚举）。</param>
/// <param name="RunId">所属作用域键（与宿主 run 身份同键）。</param>
/// <param name="Round">所属轮（1 基）。</param>
/// <param name="Owner">归属标记（执行端名 / 成员名；可空）。</param>
/// <param name="DeadlineUtc">本调用绝对截止（可空 = 继承轮截止）。</param>
/// <param name="AllowSilenceFor">允许的静默窗口（可空 = 继承轮策略）。</param>
public sealed record CallDescriptor(
    string CallId,
    string Kind,
    string RunId,
    int Round,
    string? Owner = null,
    DateTimeOffset? DeadlineUtc = null,
    TimeSpan? AllowSilenceFor = null);

/// <summary>
/// 调用生命周期证据（**五层判活的宿主侧数据**）——回答「最后推进是什么时候」以及「推进属于哪一层」。
/// <para>纪律：<see cref="LastProgressAt"/> 只由「对端确有效果」的证据推进；进程存活不算推进（L0 单独一层）。</para>
/// </summary>
/// <param name="StartedAt">调用发起时刻。</param>
/// <param name="LastProgressAt">最后一次有效推进（Byte / Control / Stage（换名）/ Output）。</param>
/// <param name="LastByteAt">最后一次网络字节。</param>
/// <param name="LastControlAt">最后一次控制帧（心跳 / 状态）。</param>
/// <param name="LastStageAt">最后一次阶段推进。</param>
/// <param name="LastOutputAt">最后一次流式输出。</param>
/// <param name="LastProcessAt">最后一次进程存活证据（不算推进）。</param>
/// <param name="LastStageName">最后阶段名（同名重复不推进）。</param>
/// <param name="LastFrameKind">最后帧种类（诊断用）。</param>
/// <param name="StageRepeatCount">同名阶段重复次数（卡死定位：重复多而无换名 = 原地打转）。</param>
public readonly record struct CallEvidence(
    DateTimeOffset StartedAt,
    DateTimeOffset LastProgressAt,
    DateTimeOffset? LastByteAt,
    DateTimeOffset? LastControlAt,
    DateTimeOffset? LastStageAt,
    DateTimeOffset? LastOutputAt,
    DateTimeOffset? LastProcessAt,
    string? LastStageName,
    string? LastFrameKind,
    int StageRepeatCount)
{
    /// <summary>距最后一次推进的时长（判活直接消费）。</summary>
    public TimeSpan ProgressAge => DateTimeOffset.UtcNow - LastProgressAt;
}

/// <summary>调用故障（结构化：类别 + 阶段 + 有界消息 + 证据快照）。</summary>
public sealed record CallFailure(
    CallFailureKind Kind,
    string? Stage,
    string Message,
    string CallId,
    string RunId,
    int Round,
    bool Retryable,
    CallEvidence? Evidence = null)
{
    /// <summary>结构串（日志 / 结算错误清单共用；不抛）。</summary>
    public override string ToString()
        => $"call-failure.{Kind}:{CallId}@{(string.IsNullOrWhiteSpace(Stage) ? "-" : Stage)}:{Message}";
}

/// <summary>一条调用的结算记录（终态才产生）。</summary>
public sealed record CallRecord(
    string CallId,
    string Kind,
    string? Owner,
    CallOutcomeKind Outcome,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    CallFailure? Failure,
    CallEvidence Evidence);

/// <summary>在飞调用视图（只读查询用；不暴露可变租约）。</summary>
public sealed record CallInFlight(
    string CallId,
    string Kind,
    string? Owner,
    CallOutcomeKind Outcome,
    bool CancelRequested,
    CallEvidence Evidence)
{
    /// <summary>距最后一次推进的时长。</summary>
    public TimeSpan ProgressAge => Evidence.ProgressAge;
}

/// <summary>迟到帧样本（轮已结算后到达；**保留载荷**，有界采样）。</summary>
/// <param name="Kind">帧种类。</param>
/// <param name="Payload">有界载荷摘要（标量字段；长字符串截断）。</param>
/// <param name="AtUtc">到达时刻。</param>
public sealed record LateFrameSample(string Kind, IReadOnlyDictionary<string, string?> Payload, DateTimeOffset AtUtc);

/// <summary>
/// 结算选项（**结算闸门参数**）——取消原因 + 排空窗口 + 是否可杀。
/// <para>
/// 纪律：<see cref="Grace"/> **必填**——排空窗口是宿主的运行策略（不同宿主/不同轮次宽限不同），
/// 框架不提供缺省值（否则「框架默认值」会静默变成产品行为，违反「参数由宿主给」）。
/// </para>
/// </summary>
/// <param name="CancelReason">结算时为在飞调用登记的取消原因。</param>
/// <param name="Grace">排空窗口（取消后等待执行体自行收敛的时长；0 = 不等待）。</param>
/// <param name="KillOnAbandon">抛弃时是否杀进程（无进程句柄则无操作）。</param>
/// <param name="LateFrameCapacity">迟到帧样本上限（有界）。</param>
public sealed record CallSettlementOptions(
    CallCancelReason CancelReason,
    TimeSpan Grace,
    bool KillOnAbandon = true,
    int LateFrameCapacity = 16)
{
    /// <summary>有效排空窗口（负值归一为 0 = 不等待）。</summary>
    public TimeSpan EffectiveGrace => Grace > TimeSpan.Zero ? Grace : TimeSpan.Zero;
}

/// <summary>
/// 一次轮结算的调用报告（**「轮已结算 + 调用在飞」的唯一结构化表示**）。
/// <para>不可等待、已抛弃的调用必须出现在 <see cref="Abandoned"/> 且带 <see cref="CallFailureKind.Abandoned"/>；
/// 迟到帧在 <see cref="LateSamples"/> 中保留载荷（有界）。</para>
/// </summary>
public sealed record CallSettlement(
    string RunId,
    int Round,
    bool HadOutstanding,
    IReadOnlyList<CallRecord> Completed,
    IReadOnlyList<CallRecord> Canceled,
    IReadOnlyList<CallRecord> TimedOut,
    IReadOnlyList<CallRecord> Failed,
    IReadOnlyList<CallRecord> Abandoned,
    IReadOnlyList<LateFrameSample> LateSamples,
    int LateFrameCount,
    int MaxOutstanding,
    int OrphanBodies,
    long ElapsedMs)
{
    /// <summary>是否存在被抛弃调用（**事故可见性判据**）。</summary>
    public bool HasAbandoned => Abandoned.Count > 0;

    /// <summary>终态记录总数。</summary>
    public int TerminatedCount => Completed.Count + Canceled.Count + TimedOut.Count + Failed.Count + Abandoned.Count;

    /// <summary>空报告（无在飞调用 ⇒ 零开销路径）。</summary>
    public static CallSettlement Empty(string runId, int round, int maxOutstanding = 0, int orphanBodies = 0)
        => new(runId, round, false,
            Array.Empty<CallRecord>(), Array.Empty<CallRecord>(), Array.Empty<CallRecord>(),
            Array.Empty<CallRecord>(), Array.Empty<CallRecord>(), Array.Empty<LateFrameSample>(),
            0, maxOutstanding, orphanBodies, 0);
}

/// <summary>
/// 结算边界快照（**判活数据面**）——宿主侧回答：当前有没有在飞调用、它最后一次推进是什么时候。
/// </summary>
/// <param name="RunId">作用域键。</param>
/// <param name="Round">轮次。</param>
/// <param name="IsSealed">是否已封存（封存后新调用只能被登记为抛弃，不能真实发起）。</param>
/// <param name="OutstandingCount">仍在飞数（未终结）。</param>
/// <param name="MaxOutstanding">本轮曾经的在飞峰值。</param>
/// <param name="OrphanBodies">从轮超时接管、仍未收敛的执行体数。</param>
/// <param name="LastProgressAt">本轮所有调用中最后一次推进时刻。</param>
/// <param name="Calls">在飞明细。</param>
/// <param name="Settlement">已结算报告（未结算 = null）。</param>
public sealed record CallScopeSnapshot(
    string RunId,
    int Round,
    bool IsSealed,
    int OutstandingCount,
    int MaxOutstanding,
    int OrphanBodies,
    DateTimeOffset? LastProgressAt,
    IReadOnlyList<CallInFlight> Calls,
    CallSettlement? Settlement)
{
    /// <summary>是否存在在飞调用。</summary>
    public bool HasOutstanding => OutstandingCount > 0;

    /// <summary>距最后一次推进的时长（无在飞调用 = null）。</summary>
    public TimeSpan? ProgressAge => LastProgressAt is { } at ? DateTimeOffset.UtcNow - at : null;
}

/// <summary>
/// 一次调用的**租约**——在飞调用实体在本层的唯一形态。
/// <para>
/// 纪律：① 令牌 = 轮令牌 ∪ 调用方令牌（取消贯穿，不自建计时器；截止由执行端按 <see cref="Remaining"/> 施加）；
/// ② 调用方只报告终态（<see cref="Complete"/> / <see cref="Fail"/> / <see cref="Cancel"/>），**不释放**租约 ——
/// 释放由 <see cref="ICallScope"/> 在结算时统一执行（避免「调用方释放后结算看不见」）；
/// ③ 进程句柄可后置挂接（执行端拿到进程后再挂，用于抛弃时剥离）；
/// ④ **首终态胜出**：终态落定后任何迟到报告都是 no-op（后到终态不得覆盖首个终态）。
/// </para>
/// </summary>
public interface ICallLease
{
    /// <summary>调用身份。</summary>
    CallDescriptor Descriptor { get; }

    /// <summary>贯穿令牌（轮令牌 ∪ 调用方令牌）。</summary>
    CancellationToken Token { get; }

    /// <summary>是否仍在飞（未报告终态）。</summary>
    bool IsOutstanding { get; }

    /// <summary>是否已请求取消（尚未终结）。</summary>
    bool CancelRequested { get; }

    /// <summary>剩余时长（绝对截止 - 现在；无截止 = <see cref="TimeSpan.MaxValue"/>）。</summary>
    TimeSpan Remaining { get; }

    /// <summary>证据快照（「最后一次推进是什么时候」）。</summary>
    CallEvidence Evidence { get; }

    /// <summary>登记一次推进证据（传输层/执行端调用；同名阶段不推进，只计重复）。</summary>
    void Report(AsyncEvidenceKind kind, string? detail = null);

    /// <summary>挂接可杀对象（执行端拿到进程后挂；抛弃时使用）。</summary>
    void AttachProcess(IProcessHandle process);

    /// <summary>登记迟到帧（轮已结算 / 已封存后仍到达的载荷；有界保留）。</summary>
    void RecordLateFrame(string kind, IReadOnlyDictionary<string, string?>? payload);

    /// <summary>报告正常完成。</summary>
    void Complete();

    /// <summary>报告失败。</summary>
    void Fail(CallFailure failure);

    /// <summary>报告取消（之后仍可能需要结算排空）。</summary>
    void Cancel(CallCancelReason reason);
}

/// <summary>
/// 一轮的**调用作用域**——由结算闸门（<see cref="RunCallSettlementGate"/>）创建并持有，是本轮所有在飞调用的登记面。
/// <para>
/// 纪律：① 唯一写者 = 结算闸门；调用方只经 <see cref="Begin"/> 取租约；
/// ② <see cref="SettleAsync"/> 是轮结算的前置步骤：取消 → 排空 → 抛弃，返回结构化报告（不抛）；
/// ③ 封存后 <see cref="Begin"/> 不拒绝执行，但**登记为抛弃**并给已取消令牌（跨轮调用不得真实发起）。
/// </para>
/// </summary>
public interface ICallScope
{
    /// <summary>所属作用域键。</summary>
    string RunId { get; }

    /// <summary>所属轮。</summary>
    int Round { get; }

    /// <summary>轮令牌（轮超时 / 作用域取消贯穿源）。</summary>
    CancellationToken RoundToken { get; }

    /// <summary>轮绝对截止（可空）。</summary>
    DateTimeOffset? RoundDeadlineUtc { get; }

    /// <summary>是否已封存（结算开始即封存）。</summary>
    bool IsSealed { get; }

    /// <summary>仍在飞数。</summary>
    int OutstandingCount { get; }

    /// <summary>是否存在在飞调用（判活快判据）。</summary>
    bool HasOutstanding { get; }

    /// <summary>登记一次调用（返回租约；调用方负责在返回后报告终态）。</summary>
    /// <param name="descriptor">调用身份（缺省轮/作用域键由作用域补齐）。</param>
    /// <param name="callerToken">调用方令牌（与轮令牌合流）。</param>
    ICallLease Begin(CallDescriptor descriptor, CancellationToken callerToken = default);

    /// <summary>接管一个仍在跑的执行体（轮超时后由宿主有界执行交出）。</summary>
    void RegisterOrphan(Task body);

    /// <summary>本轮查询快照（判活数据面）。</summary>
    CallScopeSnapshot Snapshot();

    /// <summary>
    /// 结算本轮调用：封存 → 取消 → 排空（<see cref="CallSettlementOptions.EffectiveGrace"/>）→ 抛弃 → 返回报告。
    /// 幂等：重复调用返回同一份报告。
    /// </summary>
    Task<CallSettlement> SettleAsync(CallSettlementOptions options, CancellationToken ct = default);
}

/// <summary>
/// 空作用域（无结算边界的显式路径）——所有操作零开销，用于「未接线」而非「假装有账」。
/// <para>纪律：<see cref="Begin"/> 显式抛（未接线不得真实发起），不会被静默当成「本次调用无账」。</para>
/// </summary>
public sealed class NullCallScope : ICallScope
{
    /// <summary>单例。</summary>
    public static NullCallScope Instance { get; } = new();

    private NullCallScope()
    {
    }

    public string RunId => string.Empty;

    public int Round => 0;

    public CancellationToken RoundToken => CancellationToken.None;

    public DateTimeOffset? RoundDeadlineUtc => null;

    public bool IsSealed => false;

    public int OutstandingCount => 0;

    public bool HasOutstanding => false;

    public ICallLease Begin(CallDescriptor descriptor, CancellationToken callerToken = default)
        => throw new InvalidOperationException("call-scope.unbound: 未接线的路径不得发起租约调用");

    public void RegisterOrphan(Task body)
    {
    }

    public CallScopeSnapshot Snapshot()
        => new(string.Empty, 0, false, 0, 0, 0, null, Array.Empty<CallInFlight>(), null);

    public Task<CallSettlement> SettleAsync(CallSettlementOptions options, CancellationToken ct = default)
        => Task.FromResult(CallSettlement.Empty(string.Empty, 0));
}
