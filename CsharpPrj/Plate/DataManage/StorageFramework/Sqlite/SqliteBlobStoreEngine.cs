using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>内容寻址 Blob 存储表结构描述：表名/列名/摘要函数/时钟全部可注入。</summary>
public sealed class SqliteBlobStoreSchema
{
    public string ObjectTable { get; init; } = "blob_object";
    public string ReferenceTable { get; init; } = "blob_reference";
    public string StatsTable { get; init; } = "blob_store_stats";
    public string DigestColumn { get; init; } = "digest";
    public string BytesColumn { get; init; } = "bytes";
    public string CodecColumn { get; init; } = "codec";
    public string PayloadColumn { get; init; } = "payload";
    public string CreatedAtColumn { get; init; } = "created_at_utc";
    public string RefOwnerTableColumn { get; init; } = "owner_table";
    public string RefOwnerKeyColumn { get; init; } = "owner_key";
    public string RefRoleColumn { get; init; } = "role";
    public string RefDigestColumn { get; init; } = "digest";
    public string RefCreatedAtColumn { get; init; } = "created_at_utc";
    public string StatsIdColumn { get; init; } = "id";
    public int StatsIdValue { get; init; } = 1;
    public string StatsPutCountColumn { get; init; } = "put_count";
    public string StatsLogicalBytesColumn { get; init; } = "logical_bytes";
    public string StatsDedupCountColumn { get; init; } = "dedup_count";
    public Func<byte[], string>? DigestOf { get; init; }
    public Func<DateTimeOffset>? UtcNow { get; init; }
}

public sealed record SqliteBlobObjectInfo(string Digest, long Bytes, string Codec);

public sealed record SqliteBlobContent(SqliteBlobObjectInfo Ref, byte[] Payload);

public sealed record SqliteBlobPutResult(SqliteBlobObjectInfo Ref, bool Deduplicated);

public sealed record SqliteBlobReference(string OwnerTable, string OwnerKey, string Role, string Digest);

public sealed record SqliteBlobStoreStatistics(
    int UniqueBlobs,
    long StoredBytes,
    long LogicalBytes,
    long PutCount,
    long DeduplicatedPutCount,
    int ReferenceCount);

public sealed record SqliteBlobGarbageRow(string Digest, long Bytes);

public sealed record SqliteBlobGcBatchResult(IReadOnlyList<SqliteBlobGarbageRow> Selected, bool HasMore);

public sealed record SqliteBlobReferenceVerification(long Orphans, long Dangling);

/// <summary>
/// 通用 SQLite 内容寻址 Blob 存储：对象按摘要去重、引用独立登记、统计计数器递增，
/// 并提供孤儿 GC 批扫描与引用校验；对象语义与表结构由调用方描述符注入。
/// </summary>
public sealed class SqliteBlobStoreEngine
{
    private readonly SqliteDatabaseProfile? _database;
    private readonly SqliteBlobStoreSchema _schema;
    private readonly Func<byte[], string> _digestOf;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly bool _initialize;

    public SqliteBlobStoreEngine(
        SqliteDatabaseProfile database,
        SqliteBlobStoreSchema? schema = null,
        bool initialize = false)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _schema = schema ?? new SqliteBlobStoreSchema();
        _digestOf = _schema.DigestOf ?? DefaultDigest;
        _utcNow = _schema.UtcNow ?? (() => DateTimeOffset.UtcNow);
        _initialize = initialize;
    }

    private SqliteBlobStoreEngine(SqliteBlobStoreSchema? schema)
    {
        _database = null;
        _schema = schema ?? new SqliteBlobStoreSchema();
        _digestOf = _schema.DigestOf ?? DefaultDigest;
        _utcNow = _schema.UtcNow ?? (() => DateTimeOffset.UtcNow);
        _initialize = false;
    }

    /// <summary>仅用于调用方事务连接内写入/引用登记的引擎实例（不持有数据库 Profile）。</summary>
    public static SqliteBlobStoreEngine ForConnection(SqliteBlobStoreSchema? schema = null)
        => new(schema);

    public SqliteBlobStoreSchema Schema => _schema;

    private SqliteDatabaseProfile RequireDatabase()
        => _database ?? throw new InvalidOperationException("blob-store-database-required");

    public SqliteBlobPutResult Put(ReadOnlySpan<byte> payload, string codec = "identity")
    {
        var bytes = payload.ToArray();
        SqliteBlobPutResult? result = null;
        RequireDatabase().ExecuteInTransaction(connection => { result = PutOnConnection(connection, bytes, codec); }, _initialize);
        return result!;
    }

    public SqliteBlobPutResult PutOnConnection(
        SQLiteConnection connection,
        ReadOnlySpan<byte> payload,
        string codec = "identity")
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrWhiteSpace(codec)) throw new ArgumentException("blob codec empty", nameof(codec));
        var bytes = payload.ToArray();
        var digest = _digestOf(bytes);
        if (string.IsNullOrWhiteSpace(digest)) throw new InvalidOperationException("blob-digest-empty");
        var trimmedCodec = codec.Trim();
        var now = NowIso();

        var checkStatement = new SqliteSelectBuilder()
            .From(_schema.ObjectTable)
            .Select(_schema.DigestColumn, _schema.DigestColumn)
            .Select(_schema.BytesColumn, _schema.BytesColumn)
            .Select(_schema.CodecColumn, _schema.CodecColumn)
            .WhereEquals(_schema.DigestColumn, digest)
            .Limit(1)
            .Build();
        var existingRows = SqliteStatementExecutor.Query(connection, checkStatement, row =>
            new SqliteBlobObjectInfo(
                row.Text(0),
                row.IsNull(1) ? 0L : row.Long(1),
                row.IsNull(2) ? "identity" : row.Text(2)));
        SqliteBlobPutResult result;
        if (existingRows.Count > 0)
        {
            result = new SqliteBlobPutResult(existingRows[0], Deduplicated: true);
        }
        else
        {
            var insertStatement = new SqliteInsertBuilder()
                .Into(_schema.ObjectTable)
                .Value(_schema.DigestColumn, digest)
                .Value(_schema.BytesColumn, bytes.LongLength)
                .Value(_schema.CodecColumn, trimmedCodec)
                .Value(_schema.PayloadColumn, bytes)
                .Value(_schema.CreatedAtColumn, now)
                .Build();
            SqliteStatementExecutor.Execute(connection, insertStatement);
            result = new SqliteBlobPutResult(new SqliteBlobObjectInfo(digest, bytes.LongLength, trimmedCodec), Deduplicated: false);
        }

        var statsStatement = new SqliteUpdateBuilder()
            .Update(_schema.StatsTable)
            .Set(SqliteAssignment.Increment(_schema.StatsPutCountColumn, 1))
            .Set(SqliteAssignment.Increment(_schema.StatsLogicalBytesColumn, bytes.LongLength))
            .Set(SqliteAssignment.Increment(_schema.StatsDedupCountColumn, result.Deduplicated ? 1 : 0))
            .WhereEquals(_schema.StatsIdColumn, _schema.StatsIdValue)
            .Build();
        SqliteStatementExecutor.Execute(connection, statsStatement);
        return result;
    }

    public bool TryGet(string digest, out SqliteBlobContent? content)
    {
        content = null;
        if (string.IsNullOrWhiteSpace(digest)) return false;
        var database = RequireDatabase();
        if (_initialize) database.EnsureInitialized();
        var found = database.Read(connection =>
        {
            var statement = new SqliteSelectBuilder()
                .From(_schema.ObjectTable)
                .Select(_schema.DigestColumn, _schema.DigestColumn)
                .Select(_schema.BytesColumn, _schema.BytesColumn)
                .Select(_schema.CodecColumn, _schema.CodecColumn)
                .Select(_schema.PayloadColumn, _schema.PayloadColumn)
                .WhereEquals(_schema.DigestColumn, digest)
                .Limit(1)
                .Build();
            var rows = SqliteStatementExecutor.Query(connection, statement, row => new SqliteBlobContent(
                new SqliteBlobObjectInfo(
                    row.Text(0),
                    row.IsNull(1) ? 0L : row.Long(1),
                    row.IsNull(2) ? "identity" : row.Text(2)),
                row.Bytes(3) ?? Array.Empty<byte>()));
            return rows.Count == 0 ? null : rows[0];
        });
        if (found is null) return false;
        content = found;
        return true;
    }

    public bool Contains(string digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return false;
        var database = RequireDatabase();
        if (_initialize) database.EnsureInitialized();
        return database.Read(connection =>
        {
            var statement = new SqliteSelectBuilder()
                .From(_schema.ObjectTable)
                .SelectCount()
                .WhereEquals(_schema.DigestColumn, digest)
                .Build();
            return SqliteStatementExecutor.ScalarLong(connection, statement) > 0;
        });
    }

    public void AddReference(SqliteBlobReference reference)
    {
        ValidateReference(reference);
        RequireDatabase().ExecuteInTransaction(connection => AddReferenceOnConnection(connection, reference), _initialize);
    }

    public void AddReferenceOnConnection(SQLiteConnection connection, SqliteBlobReference reference)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ValidateReference(reference);
        var existsStatement = new SqliteSelectBuilder()
            .From(_schema.ObjectTable)
            .SelectCount()
            .WhereEquals(_schema.DigestColumn, reference.Digest)
            .Build();
        if (SqliteStatementExecutor.ScalarLong(connection, existsStatement) == 0)
            throw new InvalidOperationException("blob-ref-missing:" + reference.Digest);

        var insertStatement = new SqliteInsertBuilder()
            .Into(_schema.ReferenceTable)
            .Value(_schema.RefOwnerTableColumn, reference.OwnerTable)
            .Value(_schema.RefOwnerKeyColumn, reference.OwnerKey)
            .Value(_schema.RefRoleColumn, reference.Role)
            .Value(_schema.RefDigestColumn, reference.Digest)
            .Value(_schema.RefCreatedAtColumn, NowIso())
            .OnConflictUpdate(
                new[] { _schema.RefOwnerTableColumn, _schema.RefOwnerKeyColumn, _schema.RefRoleColumn },
                new[] { _schema.RefDigestColumn, _schema.RefCreatedAtColumn })
            .Build();
        SqliteStatementExecutor.Execute(connection, insertStatement);
    }

    public bool RemoveReference(SqliteBlobReference reference)
    {
        ValidateReference(reference);
        return RequireDatabase().ExecuteInTransaction(connection =>
        {
            var statement = new SqliteDeleteBuilder()
                .From(_schema.ReferenceTable)
                .WhereEquals(_schema.RefOwnerTableColumn, reference.OwnerTable)
                .WhereEquals(_schema.RefOwnerKeyColumn, reference.OwnerKey)
                .WhereEquals(_schema.RefRoleColumn, reference.Role)
                .Build();
            return SqliteStatementExecutor.Execute(connection, statement) > 0;
        }, _initialize);
    }

    public int ReferenceCount(string digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return 0;
        var database = RequireDatabase();
        if (_initialize) database.EnsureInitialized();
        return database.Read(connection =>
        {
            var statement = new SqliteSelectBuilder()
                .From(_schema.ReferenceTable)
                .SelectCount()
                .WhereEquals(_schema.RefDigestColumn, digest)
                .Build();
            return SqliteStatementExecutor.ScalarInt(connection, statement);
        });
    }

    public SqliteBlobStoreStatistics Stats()
    {
        var database = RequireDatabase();
        if (_initialize) database.EnsureInitialized();
        return database.Read(connection =>
        {
            var objectStatement = new SqliteSelectBuilder()
                .From(_schema.ObjectTable)
                .Select(SqliteSelectItem.Count("c"))
                .Select(SqliteSelectItem.Sum(_schema.BytesColumn, "b", coalesceZero: true))
                .Build();
            var objectRow = SqliteStatementExecutor.Query(connection, objectStatement,
                row => (Unique: row.Int32(0), Stored: row.Long(1)));
            var unique = objectRow.Count > 0 ? objectRow[0].Unique : 0;
            var stored = objectRow.Count > 0 ? objectRow[0].Stored : 0L;

            var references = SqliteStatementExecutor.ScalarInt(connection,
                new SqliteSelectBuilder().From(_schema.ReferenceTable).SelectCount().Build());

            long putCount = 0, logical = 0, dedup = 0;
            var counters = new SqliteSelectBuilder()
                .From(_schema.StatsTable)
                .Select(_schema.StatsPutCountColumn, _schema.StatsPutCountColumn)
                .Select(_schema.StatsLogicalBytesColumn, _schema.StatsLogicalBytesColumn)
                .Select(_schema.StatsDedupCountColumn, _schema.StatsDedupCountColumn)
                .WhereEquals(_schema.StatsIdColumn, _schema.StatsIdValue)
                .Build();
            var rows = SqliteStatementExecutor.Query(connection, counters,
                row => (Put: row.IsNull(0) ? 0L : row.Long(0),
                    Logical: row.IsNull(1) ? 0L : row.Long(1),
                    Dedup: row.IsNull(2) ? 0L : row.Long(2)));
            if (rows.Count > 0)
            {
                putCount = rows[0].Put;
                logical = rows[0].Logical;
                dedup = rows[0].Dedup;
            }
            return new SqliteBlobStoreStatistics(unique, stored, logical, putCount, dedup, references);
        });
    }

    public (int Count, long Bytes) AssessGarbage()
    {
        var database = RequireDatabase();
        if (_initialize) database.EnsureInitialized();
        return database.Read(connection =>
        {
            var statement = GarbageSelect().Build();
            var rows = SqliteStatementExecutor.Query(connection, statement,
                row => (Count: row.Int32(0), Bytes: row.Long(1)));
            return rows.Count == 0 ? (Count: 0, Bytes: 0L) : rows[0];
        });
    }

    public SqliteBlobGcBatchResult CollectGarbageBatch(
        string? cursor,
        int batchSize,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        var take = Math.Max(1, batchSize);
        var cursorText = cursor ?? string.Empty;
        return RequireDatabase().ExecuteInTransaction(connection =>
        {
            var select = new SqliteSelectBuilder()
                .From(_schema.ObjectTable, "o")
                .LeftJoin(_schema.ReferenceTable, "r", "r." + _schema.RefDigestColumn,
                    SqliteCompare.Equal, "o." + _schema.DigestColumn)
                .Select("o." + _schema.DigestColumn, "digest")
                .Select("o." + _schema.BytesColumn, "bytes")
                .WhereEquals("r." + _schema.RefDigestColumn, null)
                .Where("o." + _schema.DigestColumn, SqliteCompare.GreaterThan, cursorText)
                .OrderBy("o." + _schema.DigestColumn)
                .Limit(take + 1)
                .Build();
            var rows = SqliteStatementExecutor.Query(connection, select,
                row => new SqliteBlobGarbageRow(row.Text(0), row.Long(1)));
            var selected = new List<SqliteBlobGarbageRow>();
            var hasMore = false;
            foreach (var row in rows)
            {
                if (selected.Count >= take)
                {
                    hasMore = true;
                    break;
                }
                selected.Add(row);
            }
            if (dryRun || selected.Count == 0)
                return new SqliteBlobGcBatchResult(selected, hasMore);
            foreach (var item in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var delete = new SqliteDeleteBuilder()
                    .From(_schema.ObjectTable)
                    .WhereEquals(_schema.DigestColumn, item.Digest)
                    .Build();
                SqliteStatementExecutor.Execute(connection, delete);
            }
            return new SqliteBlobGcBatchResult(selected, hasMore);
        }, _initialize);
    }

    public SqliteBlobReferenceVerification VerifyReferences()
    {
        var database = RequireDatabase();
        if (_initialize) database.EnsureInitialized();
        return database.Read(connection =>
        {
            var orphanStatement = new SqliteSelectBuilder()
                .From(_schema.ObjectTable, "o")
                .LeftJoin(_schema.ReferenceTable, "r", "r." + _schema.RefDigestColumn,
                    SqliteCompare.Equal, "o." + _schema.DigestColumn)
                .SelectCount()
                .WhereEquals("r." + _schema.RefDigestColumn, null)
                .Build();
            var orphans = SqliteStatementExecutor.ScalarLong(connection, orphanStatement);
            var danglingStatement = new SqliteSelectBuilder()
                .From(_schema.ReferenceTable, "r")
                .LeftJoin(_schema.ObjectTable, "o", "o." + _schema.DigestColumn,
                    SqliteCompare.Equal, "r." + _schema.RefDigestColumn)
                .SelectCount()
                .WhereEquals("o." + _schema.DigestColumn, null)
                .Build();
            var dangling = SqliteStatementExecutor.ScalarLong(connection, danglingStatement);
            return new SqliteBlobReferenceVerification(orphans, dangling);
        });
    }

    private SqliteSelectBuilder GarbageSelect()
        => new SqliteSelectBuilder()
            .From(_schema.ObjectTable, "o")
            .LeftJoin(_schema.ReferenceTable, "r", "r." + _schema.RefDigestColumn,
                SqliteCompare.Equal, "o." + _schema.DigestColumn)
            .Select(SqliteSelectItem.Count("c"))
            .Select(SqliteSelectItem.Sum("o." + _schema.BytesColumn, "b", coalesceZero: true))
            .WhereEquals("r." + _schema.RefDigestColumn, null);

    private string NowIso() => _utcNow().ToString("o", CultureInfo.InvariantCulture);

    private static string DefaultDigest(byte[] payload)
        => "sha256:" + Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

    private static void ValidateReference(SqliteBlobReference reference)
    {
        if (reference is null) throw new ArgumentNullException(nameof(reference));
        if (string.IsNullOrWhiteSpace(reference.OwnerTable))
            throw new ArgumentException("blob-ref-owner-table-empty");
        if (string.IsNullOrWhiteSpace(reference.OwnerKey))
            throw new ArgumentException("blob-ref-owner-key-empty");
        if (string.IsNullOrWhiteSpace(reference.Role))
            throw new ArgumentException("blob-ref-role-empty");
        if (string.IsNullOrWhiteSpace(reference.Digest))
            throw new ArgumentException("blob-ref-digest-empty");
    }
}
