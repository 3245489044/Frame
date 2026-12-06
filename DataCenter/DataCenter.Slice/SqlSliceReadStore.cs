using System.Data.SQLite;
using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>
/// 只读载体（跨线程查询）：每次调用另开只读连接（不占写权、不参与事务门）。
/// 查询语义仍由 <see cref="SliceQuery"/> 单源实现，本类只做连接生命周期。
/// </summary>
public sealed class SqlSliceReadStore : ISliceReadStore, ISliceSpanSource
{
    private readonly string _connectionString;

    public SqlSliceReadStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) throw new ArgumentException("连接串不能为空。", nameof(connectionString));
        _connectionString = connectionString;
    }

    /// <summary>创建只读查询门面（使用层唯一入口）。</summary>
    public static ISliceReader CreateReader(string connectionString) => new SliceReader(new SqlSliceReadStore(connectionString));

    public bool HasBlob(ContentId id) => With(store => store.HasBlob(id));

    public byte[]? GetBlob(ContentId id) => With(store => store.GetBlob(id));

    public IReadOnlyList<ChangeRecord> GetChanges(long seqLoExclusive, long seqHiInclusive)
        => With(store => store.GetChanges(seqLoExclusive, seqHiInclusive));

    public IReadOnlyList<ChangeRecord> GetHistory(string table, string key)
        => With(store => store.GetHistory(table, key));

    public SliceHeadRecord? GetHead(string table, string key) => With(store => store.GetHead(table, key));

    public IReadOnlyList<CommitRecord> GetCommits() => With(store => store.GetCommits());

    public CommitRecord? GetCommit(string commitId) => With(store => store.GetCommit(commitId));

    public IReadOnlyList<SliceRef> GetRefs() => With(store => store.GetRefs());

    public IReadOnlyList<GapRecord> GetGaps() => With(store => store.GetGaps());

    public IReadOnlyList<CoverageGapRecord> GetCoverageGaps() => With(store => store.GetCoverageGaps());

    public IReadOnlyList<AnchorRecord> GetAnchors() => With(store => store.GetAnchors());

    public long GetMaxSeq() => With(store => store.GetMaxSeq());

    /// <summary>按通用坐标取区间变更（差值语义仍在 <see cref="SliceQuery"/>；本类只做 SQL 取数）。</summary>
    public IReadOnlyList<ChangeRecord> GetChangesBySpan(
        string? scopeId, string? segmentId, int? ordinal, long seqLoExclusive, long seqHiInclusive)
        => With(store => ((SqlSliceStore)store).GetChangesBySpan(
            scopeId, segmentId, ordinal, seqLoExclusive, seqHiInclusive));

    private T With<T>(Func<ISliceReadStore, T> query)
    {
        using var connection = OpenReadOnly();
        return query(new SqlSliceStore(connection));
    }

    private SQLiteConnection OpenReadOnly()
    {
        var builder = new SQLiteConnectionStringBuilder(_connectionString)
        {
            ReadOnly = true,
            FailIfMissing = true,
        };
        var connection = new SQLiteConnection(builder.ConnectionString);
        connection.Open();
        return connection;
    }
}
