using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Share.CommitKernel;

namespace Share.DataSlice;

/// <summary>
/// 提交事实 → 切面变更草稿（K3 观察桥）：实现 <see cref="ICommitObserver"/>，消费 <see cref="CommitReceipt.Changes"/>。
/// <para>纪律：① 只入队，不阻塞提交主路径；② 落账由调用方显式 <see cref="DrainAsync"/> 驱动（禁隐藏后台线程，
/// 否则观察者失败不可见）；③ 与 SQLite 钩子并存期只允许一侧为主账（对账期由装配决定，禁双写）。</para>
/// <para>映射：<see cref="CommitOp.Put"/> ⇒ <see cref="ChangeOp.Update"/>（整行 upsert）；<see cref="CommitOp.Delete"/> ⇒ <see cref="ChangeOp.Delete"/>。</para>
/// </summary>
public sealed class CommitFactSliceTap : ICommitObserver
{
    private readonly ISliceAppender _appender;
    private readonly ConcurrentQueue<CommitReceipt> _pending = new();
    private readonly bool _drainOnCommit;

    /// <param name="appender">切面唯一写口。</param>
    /// <param name="drainOnCommit">
    /// true = 提交出口内同步 drain（主账写失败对调用方可见，不隐藏后台线程）；
    /// false = 只入队，由调用方在运行边界显式 <see cref="DrainAsync"/>。
    /// </param>
    public CommitFactSliceTap(ISliceAppender appender, bool drainOnCommit = false)
    {
        _appender = appender ?? throw new ArgumentNullException(nameof(appender));
        _drainOnCommit = drainOnCommit;
    }

    /// <summary>待落账提交数（诊断用；长期不为 0 说明 Drain 未接线）。</summary>
    public int PendingCount => _pending.Count;

    /// <inheritdoc />
    public void OnCommitted(CommitReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        // 只有已完成（Committed/Replayed）带变更事实的提交才入队；Accepted/Rejected 不产生切面。
        if (receipt.Changes.Count == 0) return;
        _pending.Enqueue(receipt);

        // 主账档：提交出口内同步 drain（失败上抛 ⇒ 网关观察失败计数可见；禁隐藏线程）。
        if (_drainOnCommit) DrainAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// 把已入队的提交事实追加到切面（一次提交 = 一个 <see cref="CommitDraft"/>）。
    /// <para>返回已落账的提交数；单条失败不吞（异常上抛由调用方可见化）。</para>
    /// </summary>
    public async Task<int> DrainAsync(CancellationToken ct = default)
    {
        var committed = 0;
        while (_pending.TryDequeue(out var receipt))
        {
            var drafts = BuildDrafts(receipt);
            if (drafts.Count == 0) continue;

            var first = receipt.Changes[0];
            var commit = new CommitDraft(
                first.CommitId,
                first.At,
                first.Cause,
                Parent: null,
                CommitKind.Normal,
                DeferCommit: false,
                Coordinates: null);

            await _appender.AppendAsync(drafts, commit, ct).ConfigureAwait(false);
            committed++;
        }

        return committed;
    }

    private static List<ChangeDraft> BuildDrafts(CommitReceipt receipt)
    {
        var drafts = new List<ChangeDraft>(receipt.Changes.Count);
        foreach (var fact in receipt.Changes)
        {
            var mutation = fact.Mutation;
            var content = mutation.Op == CommitOp.Delete ? null : mutation.Next;
            var bytes = content is null ? 0 : Encoding.UTF8.GetByteCount(content);
            var op = mutation.Op == CommitOp.Delete ? ChangeOp.Delete : ChangeOp.Update;
            drafts.Add(new ChangeDraft(mutation.Table, mutation.Key, op, content, bytes, fact.At));
        }

        return drafts;
    }
}
