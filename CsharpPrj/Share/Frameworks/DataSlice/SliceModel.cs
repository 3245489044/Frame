using Share.ContextGeometry;

namespace Share.DataSlice;

/// <summary>内容标识：SHA-256 小写十六进制。唯一哈希实现 = <see cref="ContentHash"/>（禁新增第二处）。</summary>
public readonly record struct ContentId(string Hash)
{
    public static ContentId FromText(string? text) => new(ContentHash.Sha256Hex(text));

    public override string ToString() => Hash;
}

/// <summary>
/// 通用运行坐标（中性名，不解释业务语义）：作用域 / 执行段 / 段内序号 / 执行体。
/// <para>由消费方投影到 cause_json；本内核只保存与比较，不解释任何业务边界语义。</para>
/// </summary>
public sealed record SliceCoordinates(
    string? ScopeId = null,
    string? SegmentId = null,
    int? Ordinal = null,
    string? ActorId = null)
{
    public static SliceCoordinates Empty { get; } = new();
}

/// <summary>变更操作。数值与落库编码一致（0..4）。</summary>
public enum ChangeOp
{
    Insert = 0,
    Update = 1,
    Delete = 2,
    Ddl = 3,
    Bulk = 4,
}

/// <summary>提交种类：普通 / 批量降采样 / 结构变更 / 修复。</summary>
public enum CommitKind
{
    Normal = 0,
    Bulk = 1,
    Ddl = 2,
    Repair = 3,
}

/// <summary>键级差异种类。</summary>
public enum ChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>一条变更（已落账形态）。<see cref="Prev"/>/<see cref="Next"/> 为内容哈希；Ddl/Bulk 允许 <see cref="Next"/> 为空。</summary>
public sealed record ChangeRecord(
    long Seq,
    string CommitId,
    string SourceKey,
    string Table,
    string Key,
    ChangeOp Op,
    ContentId? Prev,
    ContentId? Next,
    long Bytes,
    DateTimeOffset At,
    string? CauseJson,
    SliceCoordinates? Coordinates = null);

/// <summary>一次提交（一事务 = 一提交）。</summary>
public sealed record CommitRecord(
    string CommitId,
    long SeqLo,
    long SeqHi,
    DateTimeOffset At,
    string? CauseJson,
    string? Parent,
    CommitKind Kind);

/// <summary>命名切片引用（时间切片的定位键）。同名重复 = 红（值不可变）。</summary>
public sealed record SliceRef(string Scope, string Name, long Seq, string CommitId);

/// <summary>缺口记录：未捕获区间必须显式登记，禁以「没有记录」暗示「没有变更」。</summary>
public sealed record GapRecord(long SeqLo, long SeqHi, string Reason, DateTimeOffset At);

/// <summary>覆盖缺口状态（开放式登记簿的生命周期）。</summary>
public enum CoverageGapStatus
{
    Open = 0,
    Acknowledged = 1,
    Resolved = 2,
}

/// <summary>
/// 覆盖缺口（未入账事项登记）：该表**有写入**但**未形成可重放行账**。
/// <para>与 <see cref="GapRecord"/> 严格分离：缺口不是 seq 洞里缺失的某个序号，不占 seq、不制造序列洞。</para>
/// <para>唯一键 = (源, 表, 执行)；同键重复观测只递增 <see cref="OccurrenceCount"/> 并推进 <see cref="LastSeenAt"/>。</para>
/// </summary>
public sealed record CoverageGapRecord(
    string Source,
    string Table,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    string? CommitId,
    string? RunId,
    string Cause,
    int OccurrenceCount,
    CoverageGapStatus Status = CoverageGapStatus.Open);

/// <summary>覆盖裁决（读面唯一三态；未知 ≠ 完整）。</summary>
public enum CoverageVerdict
{
    /// <summary>无开放覆盖缺口。</summary>
    Complete = 0,

    /// <summary>存在开放覆盖缺口（未捕获写入必须先可见）。</summary>
    Incomplete,

    /// <summary>该表白名单为 capture=off：不纳入捕获，也不计缺口。</summary>
    NotApplicable,

    /// <summary>登记面不可得/不可判（禁按「空集合」读成完整）。</summary>
    Unknown,
}

/// <summary>锚点：某切片点的逐表摘要，供回放一致性比对。</summary>
public sealed record AnchorRecord(long Seq, string Table, int KeyCount, ContentId Digest);

/// <summary>每键最新哈希（等价索引）。<see cref="Hash"/> 为空 = 该键当前不存在（删除后）。</summary>
public sealed record SliceHeadRecord(long Seq, ContentId? Hash);

/// <summary>
/// 待追加的变更草稿（内容为原文，哈希与 blob 由追加器统一处理）。
/// <para><see cref="CauseJson"/> 为空 ⇒ 回退提交级 cause（零回归）；非空 ⇒ 该键专属原因（效果/完成证据按键落账）。</para>
/// <para>位置参数保持不变（二进制兼容：既有适配层按 6 参构造）；新字段以 init 属性追加。</para>
/// </summary>
public sealed record ChangeDraft(string Table, string Key, ChangeOp Op, string? Content, long Bytes, DateTimeOffset At)
{
    /// <summary>该键专属原因载荷（null ⇒ 回退提交级 cause）。</summary>
    public string? CauseJson { get; init; }
}

/// <summary>待追加的提交草稿。<see cref="DeferCommit"/> = 只记区间、不写提交行（事务内分语句落账时使用）。</summary>
public sealed record CommitDraft(
    string CommitId,
    DateTimeOffset At,
    string? CauseJson,
    string? Parent,
    CommitKind Kind,
    bool DeferCommit = false,
    SliceCoordinates? Coordinates = null);

/// <summary>追加结果（空结果 = 本次无变更）。</summary>
public sealed record SliceAppendResult(long SeqLo, long SeqHi, int ChangeCount)
{
    public static readonly SliceAppendResult Empty = new(0, 0, 0);

    public bool HasChanges => ChangeCount > 0;
}

/// <summary>切片点状态。<see cref="Decidable"/>=false 时不可判定（区间含缺口）。</summary>
public sealed record SliceState(bool Decidable, ContentId? Hash, string? Reason)
{
    public static SliceState Undecidable(string reason) => new(false, null, reason);
}

/// <summary>键级差异项。</summary>
public sealed record SliceDiffEntry(string Table, string Key, ChangeKind Kind, ContentId? Before, ContentId? After);

/// <summary>区间差异。<see cref="Decidable"/>=false 时不可判定（区间含缺口）。</summary>
public sealed record SliceDiff(bool Decidable, string? Reason, IReadOnlyList<SliceDiffEntry> Entries);

/// <summary>回放结果。</summary>
public sealed record SliceMaterializeResult(bool Ok, string? Reason, int KeysWritten);

/// <summary>读面缺口裁决（material gap / holes / duplicates 的单一载体；三处读面共用）。</summary>
public sealed record SliceGapVerdict(int MaterialGapCount, int Holes, int Duplicates);

/// <summary>差值粒度：键级可判 / 只能表级（含 Bulk）· 不可判定（含真实缺口）。</summary>
public enum SliceGranularity
{
    Key = 0,
    Table = 1,
    Undecidable = 2,
}

/// <summary>区间内单键的净差（首尾哈希 + 过程统计）。<see cref="NetNoop"/> = 有 op 但首尾相同（改了又改回）。</summary>
public sealed record SliceDeltaEntry(
    string Table,
    string Key,
    ChangeKind Kind,
    ContentId? Before,
    ContentId? After,
    int Ops,
    long Bytes,
    long SeqLo,
    long SeqHi,
    int WriterCount,
    bool NetNoop);

/// <summary>区间差统计。<see cref="Changes"/> = 区间内全部 op 数；其余为键级计数。</summary>
public sealed record SliceDeltaStats(
    int Changes,
    int Added,
    int Removed,
    int Changed,
    int NetNoop,
    int Tables,
    int NonInsertOps = 0,
    double CauseCoverage = 1.0)
{
    public int ChangedKeys => Added + Removed + Changed;
}

/// <summary>区间差值。<see cref="Decidable"/>=false 时 <see cref="Reason"/> 给出不可判定来源。</summary>
public sealed record SliceDelta(
    bool Decidable,
    string? Reason,
    SliceGranularity Granularity,
    IReadOnlyList<SliceDeltaEntry> Entries,
    SliceDeltaStats Stats)
{
    public static SliceDelta Undecidable(string reason)
        => new(false, reason, SliceGranularity.Undecidable,
            Array.Empty<SliceDeltaEntry>(), new SliceDeltaStats(0, 0, 0, 0, 0, 0));
}

/// <summary>只读快照（不写文件）：键 → 最新哈希（null = 当前不存在）。缺口 ⇒ 不可判定，不伪造空集。</summary>
public sealed record SliceSnapshot(
    bool Decidable,
    string? Reason,
    IReadOnlyDictionary<(string Table, string Key), ContentId?> Entries)
{
    public static SliceSnapshot Undecidable(string reason)
        => new(false, reason, new Dictionary<(string Table, string Key), ContentId?>());
}
