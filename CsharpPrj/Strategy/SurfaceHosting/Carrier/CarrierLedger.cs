#nullable enable

using System;
using System.Threading;

namespace Strategy.SurfaceHosting.Carrier;

/// <summary>
/// 装配/踢拍账（供健康快照与判据读取）：每项只有一个写入者（本类），读侧只投影。
/// <para>用途：<c>AttachEffects</c> 每窗口恒为 1（第二次装配副作用增量为 0）、
/// 踢拍被在飞挡回的次数、装配/摘除失败次数。</para>
/// </summary>
public sealed class CarrierLedger
{
    private long _attachEffects;
    private long _attachFailures;
    private long _detaches;
    private long _detachFailures;
    private long _kicks;
    private long _skipped;
    private long _tickFailures;

    /// <summary>真正执行过装配副作用的次数（每窗口应恒为 1）。</summary>
    public long AttachEffects => Interlocked.Read(ref _attachEffects);

    /// <summary>装配失败次数（失败后可重试，但不得留下半装配）。</summary>
    public long AttachFailures => Interlocked.Read(ref _attachFailures);

    /// <summary>收口次数。</summary>
    public long Detaches => Interlocked.Read(ref _detaches);

    /// <summary>收口失败次数。</summary>
    public long DetachFailures => Interlocked.Read(ref _detachFailures);

    /// <summary>取得在飞权的踢拍次数。</summary>
    public long Kicks => Interlocked.Read(ref _kicks);

    /// <summary>被在飞拍挡回、转为尾随合并的请求次数。</summary>
    public long Skipped => Interlocked.Read(ref _skipped);

    /// <summary>拍执行体抛错次数（已归因）。</summary>
    public long TickFailures => Interlocked.Read(ref _tickFailures);

    internal void NoteAttachEffects() => Interlocked.Increment(ref _attachEffects);

    internal void NoteAttachFailure() => Interlocked.Increment(ref _attachFailures);

    internal void NoteDetach() => Interlocked.Increment(ref _detaches);

    internal void NoteDetachFailure() => Interlocked.Increment(ref _detachFailures);

    internal void NoteKick() => Interlocked.Increment(ref _kicks);

    internal void NoteSkipped() => Interlocked.Increment(ref _skipped);

    internal void NoteTickFailure() => Interlocked.Increment(ref _tickFailures);
}

/// <summary>装配一次闸的结果（成功/已装配/失败三态 + 可读原因）。</summary>
public readonly record struct CarrierAttachResult(bool Attached, bool Already, string? Failure)
{
    /// <summary>本次真的执行了装配副作用。</summary>
    public static CarrierAttachResult AttachedNow => new(true, false, null);

    /// <summary>已装配过（本次副作用增量为 0）。</summary>
    public static CarrierAttachResult AlreadyAttached => new(false, true, null);

    /// <summary>装配失败（副作用已回滚）。</summary>
    public static CarrierAttachResult Failed(string failure) => new(false, false, failure);

    /// <summary>是否可用（本次装配成功或此前已装配）。</summary>
    public bool Succeeded => Attached || Already;
}

/// <summary>收口结果三态。</summary>
public enum CarrierDetachOutcome
{
    /// <summary>已收口。</summary>
    Detached = 0,

    /// <summary>未装配，无需收口。</summary>
    NotAttached = 1,

    /// <summary>收口过程抛错（已归因；账本仍置为未装配，避免二次收口）。</summary>
    Failed = 2,
}

/// <summary>收口报告。</summary>
public readonly record struct CarrierDetachReport(CarrierDetachOutcome Outcome, string? Failure)
{
    /// <summary>已收口。</summary>
    public static readonly CarrierDetachReport Detached = new(CarrierDetachOutcome.Detached, null);

    /// <summary>未装配。</summary>
    public static readonly CarrierDetachReport NotAttached = new(CarrierDetachOutcome.NotAttached, null);

    /// <summary>收口失败。</summary>
    public static CarrierDetachReport Failed(string failure) => new(CarrierDetachOutcome.Failed, failure);
}

/// <summary>脏源类别（只进日志与账本，不作为调度器 scope 键）。</summary>
public readonly record struct DirtyReason(string Code)
{
    /// <summary>全量首帧/未知来源。</summary>
    public static DirtyReason Full => new("full");

    public override string ToString() => Code;
}
