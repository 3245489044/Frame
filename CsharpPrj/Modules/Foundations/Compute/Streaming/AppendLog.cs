using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Compute.Streaming;

/// <summary>追加游标：0 = 无游标（从头读）；&gt; 0 = 已提交序号。</summary>
public readonly record struct AppendCursor(long Value)
{
    /// <summary>无游标。</summary>
    public static AppendCursor None => default;

    /// <summary>是否为空游标。</summary>
    public bool IsEmpty => Value <= 0;

    /// <summary>下一个游标（溢出 ⇒ 抛，不静默回绕）。</summary>
    public AppendCursor Next() => new(checked(Value + 1));

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>流条目状态（两阶段）：读侧只认 <see cref="Committed"/>。</summary>
public enum AppendEntryState
{
    /// <summary>已登记、尚未确认（读侧不可见）。</summary>
    Pending = 0,

    /// <summary>已提交（读侧可见，可重放/折叠）。</summary>
    Committed = 1,

    /// <summary>已中止（读侧不可见，可被同键同载荷重试覆盖）。</summary>
    Aborted = 2,
}

/// <summary>
/// 一条已入流的条目（序号由实现分配，调用方不得自带）。
/// <para>序号语义 = 该流内的提交顺序；条目自身版本（若有）由 <typeparamref name="TEntry"/> 承载，二者不混用。</para>
/// </summary>
/// <param name="Sequence">流内序号（&gt; 0）。</param>
/// <param name="IdempotencyKey">幂等键（流内唯一）。</param>
/// <param name="Payload">载荷（记录体；禁匿名 JSON 字符串由实现/消费方约束）。</param>
/// <param name="Origin">来源面（受控词由实现解释；框架不解释）。</param>
/// <param name="RecordedAt">登记时刻。</param>
/// <param name="State">条目状态（默认已提交；两阶段实现可先给 Pending）。</param>
/// <param name="PayloadDigest">载荷摘要（与幂等键共同判定重放 / 载荷不一致）。</param>
public sealed record AppendEntry<TEntry>(
    long Sequence,
    string IdempotencyKey,
    TEntry Payload,
    string Origin,
    DateTimeOffset RecordedAt,
    AppendEntryState State = AppendEntryState.Committed,
    string? PayloadDigest = null);

/// <summary>
/// 追加回执：首次追加由流分配序号；幂等键命中 ⇒ <see cref="Duplicate"/> = true（不重复记账）。
/// </summary>
/// <param name="Sequence">首次 / 本次序号。</param>
/// <param name="Duplicate">是否幂等命中。</param>
/// <param name="State">命中条目的状态（未命中 ⇒ 调用方的目标状态）。</param>
/// <param name="PayloadDigest">命中条目的载荷摘要（未命中 ⇒ null）。</param>
public sealed record AppendReceipt(
    long Sequence,
    bool Duplicate,
    AppendEntryState State = AppendEntryState.Committed,
    string? PayloadDigest = null);

/// <summary>一次续读结果：下一游标 + 本页条目 + 是否因保留窗口截断而降级为全量重读。</summary>
/// <param name="NextCursor">下一游标（本页最大序号；无条目 ⇒ 原游标）。</param>
/// <param name="Entries">条目（只含已提交；按序号升序）。</param>
/// <param name="Truncated">是否被截断（慢消费者游标早于保留窗口）。</param>
public sealed record AppendPage<TEntry>(
    long NextCursor,
    IReadOnlyList<AppendEntry<TEntry>> Entries,
    bool Truncated)
{
    /// <summary>空页（游标不变）。</summary>
    public static AppendPage<TEntry> Empty(long cursor)
        => new(cursor, Array.Empty<AppendEntry<TEntry>>(), false);
}

/// <summary>
/// 通用 append-only 变更流（单写多读、可回放、按游标续读）—— 状态面的 Record 原语载体。
/// <para>与既有 <c>DataChangeLog</c> 的分工：后者绑定 <c>DataRecord</c> 且归 Agent.Contract（数据分区）；
/// 本契约零领域类型，可承载运行事实 / 计量 / 判定 / 游标任意载荷，供 data 与 runtime 两个逻辑分区共享同一机制。</para>
/// <para>职责边界：<b>两阶段（pending → committed / aborted）与幂等由实现注入</b>；
/// 本契约只固定「分配序号 + 幂等回执 + 游标续读 + 订阅起点」四件事，不规定存储载体。</para>
/// <para>实现约束：① 序号单调连续（不跳号、不回绕）；② 读侧只回已提交；③ 有界窗口截断必须可见
/// （<see cref="AppendPage{TEntry}.Truncated"/>），不得静默丢条目。</para>
/// </summary>
/// <typeparam name="TEntry">载荷类型（记录体）。</typeparam>
public interface IAppendLog<TEntry>
{
    /// <summary>存储标识（诊断用；禁参与业务判据）。</summary>
    string LogId { get; }

    /// <summary>当前已提交流头（无已提交条目 ⇒ 0；pending / aborted 不计）。</summary>
    long Head { get; }

    /// <summary>订阅：游标落在当前流头，只收到此后追加的条目。</summary>
    long Subscribe();

    /// <summary>
    /// 追加一条条目（幂等键命中且载荷一致 ⇒ 返回首次回执，不重复追加）。
    /// <para>同键不同载荷 ⇒ 由实现拒绝（不得静默覆盖）。</para>
    /// </summary>
    ValueTask<AppendReceipt> AppendAsync(string idempotencyKey, TEntry payload, CancellationToken ct = default);

    /// <summary>按游标续读（严格大于 <paramref name="after"/> 的已提交条目，有界窗口）。</summary>
    ValueTask<AppendPage<TEntry>> ReadAsync(long after, int take, CancellationToken ct = default);
}

/// <summary>单次续读窗口上限（有界判据常量面；实现与消费方共用同一上界）。</summary>
public static class AppendLogLimits
{
    /// <summary>单页最大条目数。</summary>
    public const int MaxTake = 500;
}
