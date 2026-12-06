using System;
using System.Data.SQLite;
using Share.DataSlice;

namespace DataCenter.Slice;
/// <summary>
/// 切面追加器工厂（K3 主账档唯一构造点）：持有一条专用写连接，向业务库的 <c>slice_*</c> 表追加。
/// <para>用途 = <see cref="CommitFactSliceTap"/> 的 appender 注入；连接生命周期随本实例，
/// 禁止每次提交新建连接（避免连接风暴与事务边界漂移）。</para>
/// </summary>
public sealed class SqlSliceAppenderFactory : IDisposable
{
    private readonly SQLiteConnection _connection;
    private bool _disposed;

    private SqlSliceAppenderFactory(SQLiteConnection connection, string sourceKey, ISliceContentNormalizer? normalizer)
    {
        _connection = connection;
        SliceSchema.Ensure(_connection);
        Appender = new SliceAppender(new SqlSliceStore(_connection), sourceKey, normalizer);
    }

    /// <summary>切面唯一写口。</summary>
    public ISliceAppender Appender { get; }

    /// <summary>打开业务库并构造追加器（失败即抛，禁静默降级）。</summary>
    public static SqlSliceAppenderFactory Open(
        string connectionString, string sourceKey, ISliceContentNormalizer? normalizer = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("切面写连接串不可为空。", nameof(connectionString));
        if (string.IsNullOrWhiteSpace(sourceKey))
            throw new ArgumentException("切面 sourceKey 不可为空。", nameof(sourceKey));

        var connection = new SQLiteConnection(connectionString);
        connection.Open();
        return new SqlSliceAppenderFactory(connection, sourceKey, normalizer);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _connection.Close(); }
        finally { _connection.Dispose(); }
    }
}
