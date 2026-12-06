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

    /// <summary>按提交号取提交行（提交行幂等判据的唯一读取入口；不存在 ⇒ null）。</summary>
    CommitRecord? GetCommit(string commitId);

    IReadOnlyList<SliceRef> GetRefs();

    IReadOnlyList<GapRecord> GetGaps();

    /// <summary>覆盖缺口（未入账事项登记；与 seq 洞无关）。</summary>
    IReadOnlyList<CoverageGapRecord> GetCoverageGaps();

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
        string? causeJson,
        SliceCoordinates? coordinates = null);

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

    /// <summary>覆盖缺口登记（同 (源,表,执行) 去重：计数递增而非新增行；不写 seq）。</summary>
    void UpsertCoverageGap(CoverageGapRecord gap);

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

// 保留/归档策略（ISlicePolicy/SlicePolicy）已删除：全仓零消费者，且默认值属声明面（Scope.json）。
// 保留窗口数值若将来需要，应由声明面单源提供并由宿主显式接线，禁在此处再放一份默认值。
