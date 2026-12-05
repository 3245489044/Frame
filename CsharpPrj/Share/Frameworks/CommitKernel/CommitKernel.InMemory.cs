using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Share.CommitKernel;

/// <summary>
/// 统一提交内核的内存实现（K0–K10 的参照实现）：
/// 身份代数 → 幂等三态 → 提交（值+变更同源）→ Revision → 回执 → 单扇出。
/// <para>用途：契约验证、旁路对账（shadow）、以及作为持久实现替换时的行为基准。
/// 纪律：不解释业务；不落盘；观察者扇出在临界区之外（避免重入死锁）。</para>
/// </summary>
public sealed class InMemoryCommitKernel : ICommitKernel
{
    private sealed class IdentityState
    {
        public long Generation;
        public string Digest = string.Empty;
        public Revision Revision = Revision.None;
        public string[] AppliedKeys = Array.Empty<string>();
        public ChangeFact[] Changes = Array.Empty<ChangeFact>();
        public bool Tombstone;
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, IdentityState> _identities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Revision> _recordRevisions = new(StringComparer.Ordinal);
    private readonly ICommitObserver _observer;
    private readonly TimeProvider _clock;
    private long _sequence;
    private long _revision;
    private int _committed;
    private int _replayed;
    private int _rejected;
    private int _undecidable;

    /// <param name="observer">唯一扇出目标（null ⇒ 无观察者；装配套须显式给 CompositeCommitObserver）。</param>
    /// <param name="clock">提交时刻时钟（缺省 = 系统时钟）。</param>
    public InMemoryCommitKernel(ICommitObserver? observer = null, TimeProvider? clock = null)
    {
        _observer = observer ?? NullCommitObserver.Instance;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>观察者（供诊断读取失败计数）。</summary>
    public ICommitObserver Observer => _observer;

    /// <summary>已提交次数。</summary>
    public int CommittedCount => Volatile.Read(ref _committed);

    /// <summary>重放次数。</summary>
    public int ReplayedCount => Volatile.Read(ref _replayed);

    /// <summary>拒绝次数。</summary>
    public int RejectedCount => Volatile.Read(ref _rejected);

    /// <summary>不可判定次数。</summary>
    public int UndecidableCount => Volatile.Read(ref _undecidable);

    /// <summary>当前最新 Revision。</summary>
    public Revision CurrentRevision => new(Interlocked.Read(ref _revision));

    /// <summary>
    /// 登记一次不可判定（显式出口；不推进 Revision、不扇出）。
    /// <para>调用方据回执 <see cref="CommitOutcome.Undecidable"/> 出 report，禁转 Committed（K9）。</para>
    /// </summary>
    public CommitReceipt ReportUndecidable(CommitIdentity identity, string reason)
    {
        ArgumentNullException.ThrowIfNull(identity);
        Interlocked.Increment(ref _undecidable);
        return CommitReceipt.UndecidableOf(identity, reason, CurrentRevision);
    }

    /// <inheritdoc />
    public async Task<CommitReceipt> CommitAsync(CommitIntent intent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        intent.Validate();

        CommitReceipt receipt;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            receipt = CommitCore(intent);
        }
        finally
        {
            _gate.Release();
        }

        // 扇出在临界区之外：观察者重入内核不会死锁；且提交已成立，观察者失败不回滚（K5）。
        if (receipt.Outcome is CommitOutcome.Committed or CommitOutcome.Replayed)
        {
            _observer.OnCommitted(receipt);
        }

        return receipt;
    }

    private CommitReceipt CommitCore(CommitIntent intent)
    {
        var identity = intent.Identity;
        if (!_identities.TryGetValue(identity.LogicalKey, out var state))
        {
            return Apply(intent, state: null);
        }

        var decision = CommitDecisionTable.Decide(
            state.Generation, state.Digest, identity.Generation, identity.Digest);

        switch (decision)
        {
            case CommitDecision.GenerationRegressed:
                Interlocked.Increment(ref _rejected);
                return CommitReceipt.Rejected(identity, CommitReasons.GenerationRegressed, state.Revision);

            case CommitDecision.PayloadMismatch:
                Interlocked.Increment(ref _rejected);
                return CommitReceipt.Rejected(identity, CommitReasons.PayloadMismatch, state.Revision);

            case CommitDecision.Replay:
                Interlocked.Increment(ref _replayed);
                return new CommitReceipt(
                    CommitOutcome.Replayed,
                    state.Revision,
                    identity,
                    Duplicate: true,
                    state.AppliedKeys,
                    state.Changes,
                    TombstoneKey: state.Tombstone ? state.AppliedKeys.FirstOrDefault() : null,
                    Reason: "commit-replay");

            default:
                return Apply(intent, state);
        }
    }

    private CommitReceipt Apply(CommitIntent intent, IdentityState? state)
    {
        var identity = intent.Identity;

        // 乐观并发：期望版本必须等于当前逻辑键版本（0 = 无期望）。
        if (intent.ExpectedRevision > 0)
        {
            var current = state?.Revision.Value ?? 0;
            if (current != intent.ExpectedRevision)
            {
                Interlocked.Increment(ref _rejected);
                return CommitReceipt.Rejected(
                    identity, CommitReasons.RevisionConflict, new Revision(current));
            }
        }

        var revision = new Revision(Interlocked.Increment(ref _revision));
        var at = _clock.GetUtcNow();
        var changes = new List<ChangeFact>(intent.Mutations.Count);
        var applied = new List<string>(intent.Mutations.Count);
        string? tombstoneKey = null;

        foreach (var mutation in intent.Mutations)
        {
            var slot = mutation.Slot;
            if (mutation.Op == CommitOp.Delete)
            {
                _records.Remove(slot);
                tombstoneKey = mutation.Key;
            }
            else
            {
                _records[slot] = mutation.Next!;
            }

            _recordRevisions[slot] = revision;
            applied.Add(slot);

            changes.Add(new ChangeFact(
                Interlocked.Increment(ref _sequence),
                CommitIdOf(identity, revision),
                mutation,
                intent.Cause,
                at));
        }

        var entry = state ?? new IdentityState();
        entry.Generation = identity.Generation;
        entry.Digest = identity.Digest;
        entry.Revision = revision;
        entry.AppliedKeys = applied.ToArray();
        entry.Changes = changes.ToArray();
        entry.Tombstone = tombstoneKey is not null;
        _identities[identity.LogicalKey] = entry;

        Interlocked.Increment(ref _committed);

        return new CommitReceipt(
            CommitOutcome.Committed,
            revision,
            identity,
            Duplicate: false,
            applied,
            changes,
            TombstoneKey: tombstoneKey);
    }

    private static string CommitIdOf(CommitIdentity identity, Revision revision)
        => identity.LogicalKey + "#" + identity.Generation + "#" + revision.Value;

    /// <inheritdoc />
    public async Task<ProbeResult> ProbeAsync(string logicalKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(logicalKey)) return ProbeResult.Absent("logical-key-empty");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_identities.TryGetValue(logicalKey, out var state))
                return ProbeResult.Absent("commit-unknown-logical-key");

            return state.Tombstone
                ? new ProbeResult(false, state.Revision, true, "commit-tombstone")
                : ProbeResult.Present(state.Revision);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<CommitSnapshot> ReadAtAsync(Revision revision, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var records = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in _records)
            {
                if (!_recordRevisions.TryGetValue(pair.Key, out var at)) continue;
                if (at.Value > revision.Value) continue;
                records[pair.Key] = pair.Value;
            }

            return new CommitSnapshot(revision, records);
        }
        finally
        {
            _gate.Release();
        }
    }

}
