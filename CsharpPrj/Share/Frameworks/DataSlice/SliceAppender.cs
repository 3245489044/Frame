using System.Text;

namespace Share.DataSlice;

/// <summary>
/// 唯一追加实现：内容寻址去重 + 前值取自 head（不额外读旧值）+ 逐条落账 + 提交行。
/// 载体无关：SQL 与内存实现共用本逻辑（Strategy.SingleImplementation）。
/// </summary>
public sealed class SliceAppender : ISliceAppender
{
    private readonly ISliceStore _store;
    private readonly string _sourceKey;

    public SliceAppender(ISliceStore store, string sourceKey)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(sourceKey)) throw new ArgumentException("sourceKey 不能为空。", nameof(sourceKey));
        _sourceKey = sourceKey;
    }

    public Task<SliceAppendResult> AppendAsync(
        IReadOnlyList<ChangeDraft> drafts,
        CommitDraft commit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(commit);
        cancellationToken.ThrowIfCancellationRequested();

        if (drafts.Count == 0 && commit.Kind == CommitKind.Normal)
        {
            return Task.FromResult(SliceAppendResult.Empty);
        }

        long? seqLo = null;
        long seqHi = 0;

        foreach (var draft in drafts)
        {
            var next = draft.Content is null ? (ContentId?)null : ContentId.FromText(draft.Content);
            var head = _store.GetHead(draft.Table, draft.Key);
            var prev = head?.Hash;

            if (next is { } id && !_store.HasBlob(id))
            {
                _store.PutBlob(id, "raw", Encoding.UTF8.GetBytes(draft.Content!));
            }

            var seq = _store.AppendChange(
                commit.CommitId,
                _sourceKey,
                draft.Table,
                draft.Key,
                draft.Op,
                prev,
                next,
                draft.Bytes,
                draft.At,
                commit.CauseJson);

            seqLo ??= seq;
            seqHi = seq;

            // 删除 ⇒ head 置空（再插入时 prev=null，链连续）；其余 ⇒ head = 新哈希。
            _store.SetHead(draft.Table, draft.Key, draft.Op == ChangeOp.Delete ? null : next, seq);
        }

        if (!commit.DeferCommit)
        {
            AppendCommit(new CommitRecord(
                commit.CommitId,
                seqLo ?? 0,
                seqHi,
                commit.At,
                commit.CauseJson,
                commit.Parent,
                commit.Kind));
        }

        return Task.FromResult(seqLo is null
            ? SliceAppendResult.Empty
            : new SliceAppendResult(seqLo.Value, seqHi, drafts.Count));
    }

    /// <summary>提交行唯一写入口：本类内 <see cref="ISliceStore.AppendCommit"/> 的调用点恰 1 处。</summary>
    public void AppendCommit(CommitRecord commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        _store.AppendCommit(commit);
    }
}
