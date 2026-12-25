using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Threading;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace UniversalWorkflowFramework.StorageFramework.Maintenance;

/// <summary>编码 Blob 表结构：表名/列名/默认 codec 由宿主注入。</summary>
public sealed class SqliteBlobCodecSchema
{
    public string Table { get; init; } = "blob";
    public string HashColumn { get; init; } = "hash";
    public string CodecColumn { get; init; } = "codec";
    public string DataColumn { get; init; } = "data";
    public string DefaultCodec { get; init; } = "raw";
}

/// <summary>编码 Blob 行：Data 为当前 codec 编码后的载荷。</summary>
public sealed record SqliteBlobCodecRow(string Hash, string Codec, byte[]? Data);

/// <summary>游标分页结果：LastHash 为已选最后一行的 key，无行时为 null。</summary>
public sealed record SqliteBlobCodecBatch(
    IReadOnlyList<SqliteBlobCodecRow> Selected,
    bool HasMore,
    string? LastHash);

/// <summary>编码更新项：按 (Hash, OldCodec) 条件更新，避免并发覆盖。</summary>
public sealed record SqliteBlobCodecUpdate(
    string Hash,
    string OldCodec,
    string NewCodec,
    byte[] Data,
    long SavedBytes);

public sealed record SqliteBlobCodecApplyResult(int Changed, long Reclaimed);

public sealed record SqliteBlobCodecAssessment(int Count, long Bytes);

public sealed record SqliteBlobCodecStats(int RawCount, long RawBytes, int CompressedCount);

/// <summary>
/// 通用 SQLite 编码 Blob 引擎：按 codec 统计、游标批读取、条件更新与摘要校验；
/// 不包含任何压缩算法或表名语义，解码/摘要由宿主委托注入。
/// </summary>
public sealed class SqliteBlobCodecEngine
{
    private readonly SqliteDatabaseProfile _profile;
    private readonly SqliteBlobCodecSchema _schema;

    public SqliteBlobCodecEngine(SqliteDatabaseProfile profile, SqliteBlobCodecSchema schema)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        EnsureIdentifier(_schema.Table);
        EnsureIdentifier(_schema.HashColumn);
        EnsureIdentifier(_schema.CodecColumn);
        EnsureIdentifier(_schema.DataColumn);
    }

    public SqliteBlobCodecSchema Schema => _schema;

    public SqliteBlobCodecAssessment AssessExcluding(string targetCodec, params string[] excludedCodecs)
    {
        var excluded = NormalizeCodecs(excludedCodecs);
        return _profile.Read(connection =>
        {
            var builder = new SqliteSelectBuilder()
                .From(_schema.Table)
                .Select(SqliteSelectItem.Count("c"))
                .Select(SqliteSelectItem.Sum(
                    SqliteExpression.Length(SqliteExpression.Column(_schema.DataColumn)), "b", coalesceZero: true))
                .Where(SqliteWhere.Expr(
                    SqliteExpression.Lower(SqliteExpression.Column(_schema.CodecColumn)),
                    SqliteCompare.NotEqual, targetCodec));
            foreach (var codec in excluded)
            {
                builder.Where(SqliteWhere.Expr(
                    SqliteExpression.Lower(SqliteExpression.Column(_schema.CodecColumn)),
                    SqliteCompare.NotEqual, codec));
            }
            var rows = SqliteStatementExecutor.Query(
                connection, builder.Build(), row => new SqliteBlobCodecAssessment(row.Int32(0), row.Long(1)));
            return rows.Count == 0 ? new SqliteBlobCodecAssessment(0, 0) : rows[0];
        });
    }

    public SqliteBlobCodecBatch ReadBatchExcluding(
        string cursor, string targetCodec, int batchSize, params string[] excludedCodecs)
    {
        var excluded = NormalizeCodecs(excludedCodecs);
        return _profile.Read(connection =>
        {
            var builder = SelectRowBuilder()
                .Where(_schema.HashColumn, SqliteCompare.GreaterThan, cursor)
                .Where(SqliteWhere.Expr(
                    SqliteExpression.Lower(SqliteExpression.Column(_schema.CodecColumn)),
                    SqliteCompare.NotEqual, targetCodec));
            foreach (var codec in excluded)
            {
                builder.Where(SqliteWhere.Expr(
                    SqliteExpression.Lower(SqliteExpression.Column(_schema.CodecColumn)),
                    SqliteCompare.NotEqual, codec));
            }
            builder.OrderBy(_schema.HashColumn).Limit(Math.Max(1, batchSize) + 1);
            return ReadBatchResult(connection, builder.Build(), batchSize);
        });
    }

    public SqliteBlobCodecBatch ReadBatch(string cursor, int batchSize)
    {
        return _profile.Read(connection =>
        {
            var builder = SelectRowBuilder()
                .Where(_schema.HashColumn, SqliteCompare.GreaterThan, cursor)
                .OrderBy(_schema.HashColumn)
                .Limit(Math.Max(1, batchSize) + 1);
            return ReadBatchResult(connection, builder.Build(), batchSize);
        });
    }

    public IReadOnlyList<SqliteBlobCodecRow> ReadAll()
    {
        return _profile.Read(connection =>
        {
            var statement = SelectRowBuilder().Build();
            return (IReadOnlyList<SqliteBlobCodecRow>)SqliteStatementExecutor.Query(
                connection, statement, row => MapRow(row, defaultEmptyCodec: false)).ToList();
        });
    }

    public SqliteBlobCodecApplyResult ApplyUpdates(
        IReadOnlyList<SqliteBlobCodecUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updates);
        if (updates.Count == 0) return new SqliteBlobCodecApplyResult(0, 0);
        var changed = 0;
        long reclaimed = 0;
        _profile.ExecuteInTransaction(connection =>
        {
            foreach (var update in updates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var statement = new SqliteUpdateBuilder()
                    .Update(_schema.Table)
                    .Set(SqliteAssignment.Value(_schema.CodecColumn, update.NewCodec))
                    .Set(SqliteAssignment.Value(_schema.DataColumn, update.Data))
                    .WhereEquals(_schema.HashColumn, update.Hash)
                    .WhereEquals(_schema.CodecColumn, update.OldCodec)
                    .Build();
                if (SqliteStatementExecutor.Execute(connection, statement) > 0)
                {
                    changed++;
                    reclaimed += update.SavedBytes;
                }
            }
        });
        return new SqliteBlobCodecApplyResult(changed, reclaimed);
    }

    public SqliteBlobCodecStats AssessCodecStats(string rawCodec, IReadOnlyList<string> compressedCodecs)
    {
        ArgumentNullException.ThrowIfNull(compressedCodecs);
        return _profile.Read(connection =>
        {
            var rawWhere = SqliteWhere.Expr(
                SqliteExpression.Lower(SqliteExpression.Column(_schema.CodecColumn)),
                SqliteCompare.Equal,
                rawCodec);
            var rawCount = SqliteStatementExecutor.ScalarInt(connection,
                new SqliteSelectBuilder().From(_schema.Table).SelectCount().Where(rawWhere).Build());
            var rawBytes = SqliteStatementExecutor.ScalarLong(connection,
                new SqliteSelectBuilder().From(_schema.Table)
                    .Select(SqliteSelectItem.Sum(
                        SqliteExpression.Length(SqliteExpression.Column(_schema.DataColumn)), "b", coalesceZero: true))
                    .Where(SqliteWhere.Expr(
                        SqliteExpression.Lower(SqliteExpression.Column(_schema.CodecColumn)),
                        SqliteCompare.Equal,
                        rawCodec))
                    .Build());
            var compressedCount = SqliteStatementExecutor.ScalarInt(connection,
                new SqliteSelectBuilder().From(_schema.Table).SelectCount()
                    .Where(new SqliteInCondition(
                        SqliteExpression.Lower(SqliteExpression.Column(_schema.CodecColumn)),
                        compressedCodecs.Cast<object?>().ToList()))
                    .Build());
            return new SqliteBlobCodecStats(rawCount, rawBytes, compressedCount);
        });
    }

    public IReadOnlyList<string> VerifyAll(
        Func<string, byte[], byte[]> decode,
        Func<byte[], string> digest,
        int maxFailures = 20,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentNullException.ThrowIfNull(digest);
        var failures = new List<string>();
        foreach (var row in ReadAll())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hash = row.Hash;
            var codec = string.IsNullOrWhiteSpace(row.Codec) ? _schema.DefaultCodec : row.Codec;
            var data = row.Data;
            if (data is null)
            {
                failures.Add(hash + ":null-data");
                if (failures.Count >= maxFailures) break;
                continue;
            }
            try
            {
                var decoded = decode(codec, data);
                var actual = digest(decoded);
                if (!string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase))
                    failures.Add(hash + ":digest-mismatch");
            }
            catch (Exception ex)
            {
                failures.Add(hash + ":decode:" + ex.Message);
            }
            if (failures.Count >= maxFailures) break;
        }
        return failures;
    }

    private SqliteSelectBuilder SelectRowBuilder()
        => new SqliteSelectBuilder()
            .From(_schema.Table)
            .Select(_schema.HashColumn, "hash")
            .Select(_schema.CodecColumn, "codec")
            .Select(_schema.DataColumn, "data");

    private SqliteBlobCodecBatch ReadBatchResult(SQLiteConnection connection, SqliteStatement statement, int batchSize)
    {
        var rows = SqliteStatementExecutor.Query(
            connection, statement, row => MapRow(row, defaultEmptyCodec: true));
        var hasMore = rows.Count > batchSize;
        var selected = rows.Take(Math.Max(1, batchSize)).ToList();
        return new SqliteBlobCodecBatch(selected, hasMore, selected.Count > 0 ? selected[^1].Hash : null);
    }

    private SqliteBlobCodecRow MapRow(SqliteRow row, bool defaultEmptyCodec)
    {
        var hash = row.Text(0);
        var codec = row.NullableText(1);
        if (defaultEmptyCodec && string.IsNullOrWhiteSpace(codec)) codec = _schema.DefaultCodec;
        return new SqliteBlobCodecRow(hash, codec ?? string.Empty, row.Bytes(2));
    }

    private static string[] NormalizeCodecs(string[]? codecs)
        => codecs is { Length: > 0 }
            ? codecs.Where(static c => !string.IsNullOrWhiteSpace(c)).Select(static c => c.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();

    private static void EnsureIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("identifier is empty", nameof(value));
        foreach (var c in value)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_'))
                throw new ArgumentException("invalid identifier: " + value, nameof(value));
        }
    }
}
