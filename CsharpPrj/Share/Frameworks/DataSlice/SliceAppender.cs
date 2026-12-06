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
    private readonly ISliceContentNormalizer _normalizer;
    private readonly object _appendGate = new();
    private readonly Dictionary<string, long> _bulkWatermarks = new(StringComparer.Ordinal);

    public SliceAppender(ISliceStore store, string sourceKey, ISliceContentNormalizer? normalizer = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(sourceKey)) throw new ArgumentException("sourceKey 不能为空。", nameof(sourceKey));
        _sourceKey = sourceKey;
        _normalizer = normalizer ?? NullSliceContentNormalizer.Instance;
    }

    public Task<SliceAppendResult> AppendAsync(
        IReadOnlyList<ChangeDraft> drafts,
        CommitDraft commit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(commit);
        cancellationToken.ThrowIfCancellationRequested();

        if (drafts.Count == 0)
        {
            // 旧实现在此静默返回空结果（新增 AppendCommit 后该分支已不可达）；静默成功会掩盖「空批/漏草稿」。
            throw new InvalidOperationException("空草稿批：无变更不得写提交行（调用方须先判 drafts.Count）。");
        }

        long? seqLo = null;
        long seqHi = 0;

        lock (_appendGate)
        {
        foreach (var draft in drafts)
        {
            var content = draft.Content;
            var normalized = _normalizer.Normalize(draft.Table, draft.Key, content);
            var next = content is null ? (ContentId?)null : ContentId.FromText(normalized);
            var head = _store.GetHead(draft.Table, draft.Key);
            var prev = head?.Hash;

            // Bulk 降采样后，早于水位的真实键 head 不能再接新链；首次普通写从 null 重建基线。
            // 只比较持久化 change seq，不向 head.hash 写伪哈希；Bulk 后已重建的新 head 正常续链。
            if (draft.Op != ChangeOp.Bulk && head is not null
                && head.Seq < GetBulkWatermark(draft.Table)) prev = null;

            if (next is { } id && !_store.HasBlob(id))
            {
                // W5：哈希按归一化内容计算，blob 保存原文（读历史仍拿到可读原文）。
                _store.PutBlob(id, "raw", Encoding.UTF8.GetBytes(content ?? normalized));
            }

            var seq = _store.AppendChange(
                commit.CommitId,
                _sourceKey,
                draft.Table,
                draft.Key,
                draft.Op,
                draft.Op == ChangeOp.Bulk ? null : prev,
                next,
                draft.Bytes,
                draft.At,
                draft.CauseJson ?? commit.CauseJson,
                commit.Coordinates);

            WriteMeter.CountSlice(1, draft.Bytes);

            if (draft.Op == ChangeOp.Bulk) _bulkWatermarks[draft.Table] = seq;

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
            WriteMeter.CountLedger();
        }

        return Task.FromResult(seqLo is null
            ? SliceAppendResult.Empty
            : new SliceAppendResult(seqLo.Value, seqHi, drafts.Count));
        }
    }

    /// <summary>
    /// 提交行唯一写入口：同 id 同内容 ⇒ 幂等（重试安全）；同 id 不同内容 ⇒ 抛冲突（禁静默覆盖）。
    /// <para>判据载体 = 载体中的已有提交行（<see cref="ISliceReadStore.GetCommit"/>）；比较字段不含 <c>At</c>（重试时钟不同）。</para>
    /// </summary>
    public void AppendCommit(CommitRecord commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var existing = _store.GetCommit(commit.CommitId);
        if (existing is not null)
        {
            if (SameCommit(existing, commit)) return;
            throw new InvalidOperationException(
                $"commit-id-conflict: 提交行 '{commit.CommitId}' 已存在且内容不同（" +
                $"existing={existing.SeqLo}-{existing.SeqHi}/{existing.Kind}，requested={commit.SeqLo}-{commit.SeqHi}/{commit.Kind}）。");
        }

        _store.AppendCommit(commit);
    }

    /// <summary>回滚后事务内 Bulk 序号一并撤销；清空缓存，下次从已提交历史重建，避免沿用不存在的高水位。</summary>
    public void ResetBulkWatermarksAfterRollback() => _bulkWatermarks.Clear();

    private long GetBulkWatermark(string table)
    {
        // 每次键级追加读取该表 * 历史：Bulk 很少发生，而这里必须识别其他 Appender 实例刚写入的新 Bulk。
        var watermark = _store.GetHistory(table, "*")
            .Where(change => change.Op == ChangeOp.Bulk)
            .Select(change => change.Seq)
            .DefaultIfEmpty(0)
            .Max();
        _bulkWatermarks[table] = watermark;
        return watermark;
    }

    private static bool SameCommit(CommitRecord left, CommitRecord right)
        => left.SeqLo == right.SeqLo
           && left.SeqHi == right.SeqHi
           && left.Kind == right.Kind
           && string.Equals(left.CauseJson, right.CauseJson, StringComparison.Ordinal)
           && string.Equals(left.Parent, right.Parent, StringComparison.Ordinal);
}
