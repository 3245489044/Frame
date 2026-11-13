using System;
using System.Collections.Generic;
using System.Threading;
using Modules.Threading;

namespace Modules.Concurrency.Settlement;

/// <summary>
/// 调用租约实现（**在飞调用实体**）——令牌 = 轮令牌 ∪ 调用方令牌；终态由调用方报告、由结算闸门消费。
/// <para>
/// 谁写入：调用方（<see cref="Complete"/> / <see cref="Fail"/> / <see cref="Cancel"/> / <see cref="Report"/>）、
/// 结算闸门（<see cref="RequestCancel"/> / <see cref="Abandon"/>）。
/// 谁清理：结算闸门在 <see cref="ICallScope.SettleAsync"/> 内统一 <see cref="Dispose"/>（调用方不得释放）。
/// </para>
/// <para>
/// 两条不可退化语义：
/// ① **首终态胜出**——<see cref="Terminate"/> 只在 <see cref="CallOutcomeKind.InFlight"/> 时落终态，迟到报告一律 no-op；
/// ② **抛弃归责**——<see cref="Abandon"/> 必须写出调用键 / 取消原因 / 阶段 / 证据快照，不允许「静默丢弃」。
/// </para>
/// </summary>
internal sealed class CallLease : ICallLease
{
    private readonly CallScope _scope;
    private readonly CancellationTokenSource _cts;
    private readonly object _lock = new();
    private readonly List<LateFrameSample> _late = new();
    private readonly int _lateCapacity;

    private CallOutcomeKind _outcome = CallOutcomeKind.InFlight;
    private bool _cancelRequested;
    private CallCancelReason _cancelReason = CallCancelReason.Unspecified;
    private DateTimeOffset? _endedAt;
    private CallFailure? _failure;
    private IProcessHandle? _process;
    private int _lateTotal;
    private int _disposed;

    private readonly DateTimeOffset _startedAt;
    private DateTimeOffset _lastProgressAt;
    private DateTimeOffset? _lastByteAt;
    private DateTimeOffset? _lastControlAt;
    private DateTimeOffset? _lastStageAt;
    private DateTimeOffset? _lastOutputAt;
    private DateTimeOffset? _lastProcessAt;
    private string? _lastStageName;
    private string? _lastFrameKind;
    private int _stageRepeat;

    public CallLease(
        CallScope scope,
        CallDescriptor descriptor,
        CancellationToken callerToken,
        int lateCapacity,
        bool refuseOnCreate)
    {
        _scope = scope;
        Descriptor = descriptor;
        _lateCapacity = lateCapacity;
        _cts = callerToken.CanBeCanceled && scope.RoundToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(callerToken, scope.RoundToken)
            : callerToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(callerToken)
                : scope.RoundToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(scope.RoundToken)
                    : new CancellationTokenSource();

        _startedAt = DateTimeOffset.UtcNow;
        _lastProgressAt = _startedAt;
        // 令牌在构造期固定：结算释放 CTS 后，迟到调用方读取 Token 仍安全（不抛 ObjectDisposedException）。
        Token = _cts.Token;

        if (refuseOnCreate)
        {
            // 跨轮调用：直接落「抛弃」，令牌预取消（执行体不得真实发起）。
            _outcome = CallOutcomeKind.Abandoned;
            _endedAt = _startedAt;
            _cancelRequested = true;
            _cancelReason = CallCancelReason.Superseded;
            _failure = new CallFailure(
                CallFailureKind.Abandoned,
                null,
                "round-sealed: 轮已结算，拒绝新调用",
                descriptor.CallId,
                descriptor.RunId,
                descriptor.Round,
                false,
                BuildEvidence());
            CancelToken();
        }
    }

    public CallDescriptor Descriptor { get; }

    public CancellationToken Token { get; }

    public bool IsOutstanding
    {
        get { lock (_lock) return _outcome == CallOutcomeKind.InFlight; }
    }

    public bool CancelRequested
    {
        get { lock (_lock) return _cancelRequested; }
    }

    public TimeSpan Remaining
    {
        get
        {
            if (Descriptor.DeadlineUtc is not { } deadline) return TimeSpan.MaxValue;
            var left = deadline - DateTimeOffset.UtcNow;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    public CallEvidence Evidence
    {
        get { lock (_lock) return BuildEvidence(); }
    }

    /// <summary>迟到帧总数（不受样本上限影响）。</summary>
    internal int LateFrameTotal
    {
        get { lock (_lock) return _lateTotal; }
    }

    /// <summary>迟到帧样本（有界；保留载荷摘要）。</summary>
    internal IReadOnlyList<LateFrameSample> LateSamples
    {
        get { lock (_lock) return _late.ToArray(); }
    }

    public void Report(AsyncEvidenceKind kind, string? detail = null)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            if (_outcome != CallOutcomeKind.InFlight) return;   // 终态后不再推进（迟到帧走 RecordLateFrame）
            switch (kind)
            {
                case AsyncEvidenceKind.Byte:
                    _lastByteAt = now;
                    Advance(now, detail);
                    break;
                case AsyncEvidenceKind.Control:
                    _lastControlAt = now;
                    Advance(now, detail);
                    break;
                case AsyncEvidenceKind.Stage:
                    _lastStageAt = now;
                    // 同名阶段不推进（原地打转必须暴露为「重复多而无法判活」），只累计重复次数。
                    if (string.Equals(_lastStageName, detail, StringComparison.Ordinal))
                    {
                        _stageRepeat++;
                    }
                    else
                    {
                        _lastStageName = detail;
                        _stageRepeat = 0;
                        Advance(now, detail);
                    }
                    break;
                case AsyncEvidenceKind.Output:
                    _lastOutputAt = now;
                    Advance(now, detail);
                    break;
                case AsyncEvidenceKind.Process:
                    _lastProcessAt = now;    // L0：进程存活不算推进
                    break;
                default:
                    Advance(now, detail);
                    break;
            }
        }
    }

    public void AttachProcess(IProcessHandle process)
    {
        if (process is null) return;
        lock (_lock) _process = process;
    }

    public void RecordLateFrame(string kind, IReadOnlyDictionary<string, string?>? payload)
    {
        var sample = new LateFrameSample(
            string.IsNullOrWhiteSpace(kind) ? "unknown" : kind,
            payload ?? new Dictionary<string, string?>(0),
            DateTimeOffset.UtcNow);
        lock (_lock)
        {
            _lateTotal++;
            if (_lateCapacity <= 0) return;
            if (_late.Count >= _lateCapacity) _late.RemoveAt(0);
            _late.Add(sample);
            _lastFrameKind = sample.Kind;
        }
    }

    public void Complete()
    {
        if (!Terminate(CallOutcomeKind.Completed, null)) return;
        _scope.OnLeaseTerminated();
    }

    public void Fail(CallFailure failure)
    {
        if (!Terminate(CallOutcomeKind.Failed, failure)) return;
        _scope.OnLeaseTerminated();
    }

    public void Cancel(CallCancelReason reason)
    {
        // 未显式给原因 ⇒ 沿用结算边界已登记的取消原因（轮超时 / 作用域取消），保证归属不失真。
        lock (_lock)
        {
            if (reason == CallCancelReason.Unspecified && _cancelRequested) reason = _cancelReason;
        }

        var failure = new CallFailure(
            CallFailureKind.Canceled,
            null,
            $"canceled:{reason}",
            Descriptor.CallId,
            Descriptor.RunId,
            Descriptor.Round,
            false,
            Evidence);
        if (!Terminate(CallOutcomeKind.Canceled, failure, reason)) return;
        _scope.OnLeaseTerminated();
        CancelToken();
    }

    /// <summary>结算边界请求取消（非终态：执行体仍可自行报告终态）。</summary>
    internal void RequestCancel(CallCancelReason reason)
    {
        lock (_lock)
        {
            if (_outcome != CallOutcomeKind.InFlight) return;
            if (_cancelRequested) return;
            _cancelRequested = true;
            _cancelReason = reason;
        }

        if (!_cts.IsCancellationRequested) CancelToken();
    }

    /// <summary>结算边界抛弃（终态：不可等待、执行体被剥离；必须带调用键与原因 = 归责）。</summary>
    internal void Abandon(bool killProcess)
    {
        IProcessHandle? process;
        lock (_lock)
        {
            if (_outcome != CallOutcomeKind.InFlight) return;
            _outcome = CallOutcomeKind.Abandoned;
            _endedAt = DateTimeOffset.UtcNow;
            _failure = new CallFailure(
                CallFailureKind.Abandoned,
                _lastStageName,
                $"abandoned:{_cancelReason}",
                Descriptor.CallId,
                Descriptor.RunId,
                Descriptor.Round,
                false,
                BuildEvidence());
            process = _process;
        }

        if (!_cts.IsCancellationRequested) CancelToken();
        if (killProcess) process?.Kill();
        _scope.OnLeaseTerminated();
    }

    /// <summary>
    /// 结算边界统一释放（调用方不得调用）：只取消令牌并清标记，**不 Dispose** CTS ——
    /// 孤儿执行体可能仍持有 <see cref="Token"/> 并注册回调，释放会向它们抛 ObjectDisposedException。
    /// 释放后任何迟到报告都因「首终态胜出」成为 no-op。
    /// </summary>
    public void Dispose()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        CancelToken();
        Interlocked.Exchange(ref _disposed, 1);
    }

    /// <summary>取消令牌（释放后不再触碰 CTS；取消是幂等的）。</summary>
    private void CancelToken()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            if (!_cts.IsCancellationRequested) _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已被外部释放：取消语义已由终态承担。
        }
    }

    internal CallRecord ToRecord()
    {
        lock (_lock)
        {
            return new CallRecord(
                Descriptor.CallId,
                Descriptor.Kind,
                Descriptor.Owner,
                _outcome,
                _startedAt,
                _endedAt ?? DateTimeOffset.UtcNow,
                _failure,
                BuildEvidence());
        }
    }

    internal CallInFlight ToInFlight()
    {
        lock (_lock)
        {
            return new CallInFlight(
                Descriptor.CallId,
                Descriptor.Kind,
                Descriptor.Owner,
                _outcome,
                _cancelRequested,
                BuildEvidence());
        }
    }

    private bool Terminate(CallOutcomeKind outcome, CallFailure? failure, CallCancelReason reason = CallCancelReason.Unspecified)
    {
        lock (_lock)
        {
            if (_outcome != CallOutcomeKind.InFlight) return false;   // 首终态胜出（幂等）
            _outcome = outcome;
            _failure = failure;
            _endedAt = DateTimeOffset.UtcNow;
            if (reason != CallCancelReason.Unspecified) _cancelReason = reason;
            return true;
        }
    }

    private void Advance(DateTimeOffset now, string? detail)
    {
        _lastProgressAt = now;
        if (!string.IsNullOrWhiteSpace(detail)) _lastFrameKind = detail;
    }

    private CallEvidence BuildEvidence()
        => new(
            _startedAt,
            _lastProgressAt,
            _lastByteAt,
            _lastControlAt,
            _lastStageAt,
            _lastOutputAt,
            _lastProcessAt,
            _lastStageName,
            _lastFrameKind,
            _stageRepeat);
}
