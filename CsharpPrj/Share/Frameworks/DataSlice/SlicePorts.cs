namespace Share.DataSlice;

/// <summary>读侧载体抽象（只读）。实现方不得提供覆盖写当前状态的 API（SL6）。</summary>
public interface ISliceReadStore
{
    bool HasBlob(ContentId id);

    byte[]? GetBlob(ContentId id);

    /// <summary>半开区间 (seqLoExclusive, seqHiInclusive]，按 Seq 升序。</summary>
    IReadOnlyList<ChangeRecord> GetChanges(long seqLoExclusive, long seqHiInclusive);

    IReadOnlyList<ChangeRecord> GetHistory(string table, string key);

    SliceHeadRecord? GetHead(string table, string key);

    IReadOnlyList<CommitRecord> GetCommits();

    IReadOnlyList<SliceRef> GetRefs();

    IReadOnlyList<GapRecord> GetGaps();

    IReadOnlyList<AnchorRecord> GetAnchors();

    long GetMaxSeq();
}

/// <summary>写侧载体抽象（追加型，唯一写口在 <see cref="ISliceAppender"/>）。</summary>
public interface ISliceStore : ISliceReadStore
{
    void PutBlob(ContentId id, string codec, byte[] data);

    /// <summary>追加一条变更并返回分配的 seq。</summary>
    long AppendChange(
        string commitId,
        string sourceKey,
        string table,
        string key,
        ChangeOp op,
        ContentId? prev,
        ContentId? next,
        long bytes,
        DateTimeOffset at,
        string? causeJson);

    void SetHead(string table, string key, ContentId? hash, long seq);

    /// <summary>提交行写入（唯一调用方 = <see cref="ISliceAppender"/>；禁观察者/业务直写）。</summary>
    void AppendCommit(CommitRecord commit);

    /// <summary>
    /// 提交号分配：由载体持久化（进程重启续号）。
    /// <para>禁以进程内计数器当唯一来源：账本永久保留，重启从 1 重发必然与历史主键相撞。</para>
    /// </summary>
    long ReserveCommitOrdinal();

    /// <summary>
    /// 原子写批：成功一起可见，失败整体回滚（SQL = BEGIN IMMEDIATE/COMMIT，内存 = 快照回滚）。
    /// 嵌套调用内联，不新开事务。
    /// </summary>
    void ExecuteAtomic(Action action);

    /// <summary>登记命名引用；同名重复 ⇒ 抛 <see cref="InvalidOperationException"/>（ref 只增不改）。</summary>
    void AppendRef(SliceRef reference);

    void AppendGap(GapRecord gap);

    void AppendAnchor(AnchorRecord anchor);
}

/// <summary>全仓唯一写口：只有适配层持有。<c>ISliceReader</c>/<c>ISliceAppender</c> 的类型分裂保证「谁能写」在类型层绑死。</summary>
public interface ISliceAppender
{
    Task<SliceAppendResult> AppendAsync(
        IReadOnlyList<ChangeDraft> drafts,
        CommitDraft commit,
        CancellationToken cancellationToken = default);

    /// <summary>提交行唯一写入口（事务提交后补写；调用方禁直接持有 store 写提交行）。</summary>
    void AppendCommit(CommitRecord commit);
}

/// <summary>六个查询语义的只读出口（使用层唯一入口）。</summary>
public interface ISliceReader
{
    IReadOnlyList<ChangeRecord> Changes(long fromExclusive, long toInclusive);

    IReadOnlyList<ChangeRecord> History(string table, string key);

    SliceState StateAt(string table, string key, long seq);

    SliceDiff Diff(long fromExclusive, long toInclusive);

    IReadOnlyList<ChangeRecord> Timeline(string scopeName);

    SliceMaterializeResult Materialize(long seq, ISliceMaterializeSink sink);
}

/// <summary>回放目标载体（只读副本）。</summary>
public interface ISliceMaterializeSink
{
    void Write(string table, string key, byte[] content);
}

/// <summary>保留/归档与采样策略（声明值，禁硬编码）。</summary>
public interface ISlicePolicy
{
    TimeSpan RetentionWindow { get; }

    string? ArchiveTarget { get; }

    int BulkRowThreshold { get; }

    int AnchorEveryNCommits { get; }
}

/// <summary>策略默认值。</summary>
public sealed record SlicePolicy(
    TimeSpan RetentionWindow,
    string? ArchiveTarget,
    int BulkRowThreshold,
    int AnchorEveryNCommits) : ISlicePolicy
{
    public static SlicePolicy Default { get; } = new(TimeSpan.FromDays(14), null, 500, 1000);
}
