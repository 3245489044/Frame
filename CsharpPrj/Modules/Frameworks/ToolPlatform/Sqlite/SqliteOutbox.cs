using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Modules.Frameworks.ToolPlatform;

public sealed record OutboxSchema
{
    public required string TableName { get; init; }
    public string OutboxIdColumn { get; init; } = "outbox_id";
    public string IdempotencyKeyColumn { get; init; } = "idempotency_key";
    public string OriginColumn { get; init; } = "origin";
    public string PayloadColumn { get; init; } = "payload_json";
    public string StatusColumn { get; init; } = "status";
    public string AttemptsColumn { get; init; } = "attempts";
    public string NextAttemptAtColumn { get; init; } = "next_attempt_at_utc";
    public string LastErrorColumn { get; init; } = "last_error";
    public string CreatedAtColumn { get; init; } = "created_at_utc";
    public string AppliedAtColumn { get; init; } = "applied_at_utc";
    public string PendingStatus { get; init; } = WorkQueueStatus.Pending;
    public string AppliedStatus { get; init; } = WorkQueueStatus.Applied;
    public string DeadLetterStatus { get; init; } = WorkQueueStatus.DeadLetter;
}

public sealed record SqliteOutboxOptions
{
    public required OutboxSchema Schema { get; init; }
    public Func<string, bool, SQLiteConnection>? OpenConnection { get; init; }
    public Action<string>? Initialize { get; init; }
    public Func<DateTimeOffset>? UtcNow { get; init; }
}

public sealed record SqliteOutboxEntry(
    string OutboxId,
    string IdempotencyKey,
    string Origin,
    string PayloadJson,
    int Attempts,
    string? NextAttemptAtUtc);

public sealed record SqliteOutboxStats(
    int Pending,
    int Applied,
    int DeadLetter,
    int Total,
    int TotalAttempts,
    string? OldestPendingCreatedAtUtc,
    long OldestPendingLagMs);

public sealed record SqliteOutboxReplayResult(int Applied, int DeadLettered);

/// <summary>
/// SQLite 事务 Outbox 通用内核：幂等入队、pending 到期读取、应用/重试/死信状态迁移、统计与重放循环。
/// 业务载荷编解码、提交动作、应用探测与观测由调用方注入，表结构/状态词可配置。
/// </summary>
public sealed class SqliteOutbox
{
    private const int DefaultErrorMaxChars = 500;

    private readonly SqliteOutboxOptions _options;
    private readonly OutboxSchema _schema;

    public SqliteOutbox(SqliteOutboxOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _schema = options.Schema ?? throw new ArgumentException("outbox_schema_required", nameof(options));
        if (string.IsNullOrWhiteSpace(_schema.TableName))
            throw new ArgumentException("outbox_table_required", nameof(options));
    }

    public string Enqueue(
        string dbPath,
        string outboxId,
        string idempotencyKey,
        string origin,
        string payloadJson,
        string? error,
        int errorMaxChars = DefaultErrorMaxChars)
    {
        Initialize(dbPath);
        var now = NowIso();
        string persistedId = outboxId;
        using var connection = Open(dbPath, readOnly: false);
        SqliteDatabase.InImmediateTransaction(connection, () =>
        {
            var insert = new SqliteInsertBuilder()
                .Into(_schema.TableName)
                .OrIgnore()
                .Value(_schema.OutboxIdColumn, outboxId)
                .Value(_schema.IdempotencyKeyColumn, idempotencyKey)
                .Value(_schema.OriginColumn, origin)
                .Value(_schema.PayloadColumn, payloadJson)
                .Value(_schema.StatusColumn, _schema.PendingStatus)
                .Value(_schema.AttemptsColumn, 0)
                .Value(_schema.NextAttemptAtColumn, null)
                .Value(_schema.LastErrorColumn, Truncate(error, errorMaxChars))
                .Value(_schema.CreatedAtColumn, now)
                .Value(_schema.AppliedAtColumn, null)
                .Build();
            SqliteStatementRunner.Execute(connection, insert);
        });
        var lookup = SqliteSql.Select()
            .From(_schema.TableName)
            .Select(_schema.OutboxIdColumn, _schema.OutboxIdColumn)
            .WhereEquals(_schema.IdempotencyKeyColumn, idempotencyKey)
            .Limit(1)
            .Build();
        var found = SqliteStatementRunner.Query(connection, lookup,
            row => row.IsNull(0) ? null : row.Text(0)).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(found)) persistedId = found!;
        return persistedId;
    }

    public IReadOnlyList<SqliteOutboxEntry> ReadPendingDue(string dbPath, DateTimeOffset now, int limit)
    {
        Initialize(dbPath);
        var nowText = PlatformClock.ToIso(now);
        using var connection = Open(dbPath, readOnly: true);
        var statement = SqliteSql.Select()
            .From(_schema.TableName)
            .Select(_schema.OutboxIdColumn, _schema.OutboxIdColumn)
            .Select(_schema.IdempotencyKeyColumn, _schema.IdempotencyKeyColumn)
            .Select(_schema.OriginColumn, _schema.OriginColumn)
            .Select(_schema.PayloadColumn, _schema.PayloadColumn)
            .Select(_schema.AttemptsColumn, _schema.AttemptsColumn)
            .Select(_schema.NextAttemptAtColumn, _schema.NextAttemptAtColumn)
            .WhereEquals(_schema.StatusColumn, _schema.PendingStatus)
            .WhereAny(
                SqliteWhere.Eq(_schema.NextAttemptAtColumn, null),
                SqliteWhere.Eq(_schema.NextAttemptAtColumn, string.Empty),
                SqliteWhere.Lte(_schema.NextAttemptAtColumn, nowText))
            .OrderBy(_schema.CreatedAtColumn)
            .Limit(Math.Clamp(limit <= 0 ? 100 : limit, 1, 1000))
            .Build();
        return SqliteStatementRunner.QueryRows(connection, statement)
            .Select(row => new SqliteOutboxEntry(
                row.IsNull(_schema.OutboxIdColumn) ? string.Empty : row.Text(_schema.OutboxIdColumn),
                row.IsNull(_schema.IdempotencyKeyColumn) ? string.Empty : row.Text(_schema.IdempotencyKeyColumn),
                row.IsNull(_schema.OriginColumn) ? string.Empty : row.Text(_schema.OriginColumn),
                row.IsNull(_schema.PayloadColumn) ? string.Empty : row.Text(_schema.PayloadColumn),
                row.IsNull(_schema.AttemptsColumn) ? 0 : row.Int32(_schema.AttemptsColumn),
                row.NullableText(_schema.NextAttemptAtColumn)))
            .ToList();
    }

    public void MarkAppliedOnConnection(SQLiteConnection connection, string outboxId, int attempts, string now)
    {
        var update = new SqliteUpdateBuilder()
            .Update(_schema.TableName)
            .Set(SqliteAssignment.Value(_schema.StatusColumn, _schema.AppliedStatus))
            .Set(SqliteAssignment.Value(_schema.AttemptsColumn, attempts))
            .Set(SqliteAssignment.Value(_schema.NextAttemptAtColumn, null))
            .Set(SqliteAssignment.Value(_schema.AppliedAtColumn, now))
            .WhereEquals(_schema.OutboxIdColumn, outboxId)
            .Build();
        SqliteStatementRunner.Execute(connection, update);
    }

    public void MarkAppliedInTransaction(string dbPath, string outboxId, int attempts, string now)
    {
        Initialize(dbPath);
        using var connection = Open(dbPath, readOnly: false);
        SqliteDatabase.InImmediateTransaction(connection,
            () => MarkAppliedOnConnection(connection, outboxId, attempts, now));
    }

    public void MarkDeadLetter(
        string dbPath,
        string outboxId,
        int attempts,
        string? error,
        int errorMaxChars = DefaultErrorMaxChars)
    {
        Initialize(dbPath);
        using var connection = Open(dbPath, readOnly: false);
        var update = new SqliteUpdateBuilder()
            .Update(_schema.TableName)
            .Set(SqliteAssignment.Value(_schema.StatusColumn, _schema.DeadLetterStatus))
            .Set(SqliteAssignment.Value(_schema.AttemptsColumn, attempts))
            .Set(SqliteAssignment.Value(_schema.NextAttemptAtColumn, null))
            .Set(SqliteAssignment.Value(_schema.LastErrorColumn, Truncate(error, errorMaxChars)))
            .WhereEquals(_schema.OutboxIdColumn, outboxId)
            .Build();
        SqliteStatementRunner.Execute(connection, update);
    }

    public void MarkRetry(
        string dbPath,
        string outboxId,
        int attempts,
        string? error,
        string nextAttemptAtUtc,
        int errorMaxChars = DefaultErrorMaxChars)
    {
        Initialize(dbPath);
        using var connection = Open(dbPath, readOnly: false);
        var update = new SqliteUpdateBuilder()
            .Update(_schema.TableName)
            .Set(SqliteAssignment.Value(_schema.AttemptsColumn, attempts))
            .Set(SqliteAssignment.Value(_schema.NextAttemptAtColumn, nextAttemptAtUtc))
            .Set(SqliteAssignment.Value(_schema.LastErrorColumn, Truncate(error, errorMaxChars)))
            .WhereEquals(_schema.OutboxIdColumn, outboxId)
            .Build();
        SqliteStatementRunner.Execute(connection, update);
    }

    public SqliteOutboxReplayResult ReplayPending(
        string dbPath,
        int limit,
        int maxAttempts,
        Action<SqliteOutboxEntry> apply,
        Action<SqliteOutboxEntry>? onApplied = null,
        Action<SqliteOutboxEntry, Exception, string, bool>? onDeadLettered = null)
    {
        ArgumentNullException.ThrowIfNull(apply);
        var safeMaxAttempts = Math.Max(1, maxAttempts);
        var rows = ReadPendingDue(dbPath, Now(), limit);
        return ReplayPendingRows(dbPath, rows, safeMaxAttempts, apply, onApplied, onDeadLettered);
    }

    public SqliteOutboxReplayResult ReplayPendingRows(
        string dbPath,
        IReadOnlyList<SqliteOutboxEntry> rows,
        int maxAttempts,
        Action<SqliteOutboxEntry> apply,
        Action<SqliteOutboxEntry>? onApplied = null,
        Action<SqliteOutboxEntry, Exception, string, bool>? onDeadLettered = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(apply);
        var safeMaxAttempts = Math.Max(1, maxAttempts);
        var applied = 0;
        var dead = 0;
        foreach (var row in rows)
        {
            try
            {
                apply(row);
                applied++;
                onApplied?.Invoke(row);
            }
            catch (Exception ex)
            {
                var attempts = row.Attempts + 1;
                if (!SqliteTransientErrors.IsTransient(ex))
                {
                    var error = "permanent:" + ex.Message;
                    MarkDeadLetter(dbPath, row.OutboxId, attempts, error);
                    dead++;
                    onDeadLettered?.Invoke(row, ex, error, true);
                    continue;
                }
                if (WorkQueuePolicy.IsDeadLetter(attempts, safeMaxAttempts))
                {
                    var error = ex.Message;
                    MarkDeadLetter(dbPath, row.OutboxId, attempts, error);
                    dead++;
                    onDeadLettered?.Invoke(row, ex, error, false);
                }
                else
                {
                    var next = WorkQueuePolicy.NextAttemptAtUtc(Now(), attempts, safeMaxAttempts);
                    if (next is not null)
                        MarkRetry(dbPath, row.OutboxId, attempts, ex.Message, next);
                }
            }
        }
        return new SqliteOutboxReplayResult(applied, dead);
    }

    public SqliteOutboxStats GetStats(string dbPath, DateTimeOffset? now = null)
    {
        Initialize(dbPath);
        using var connection = Open(dbPath, readOnly: true);
        int CountByStatus(string? status)
        {
            var builder = SqliteSql.Select().From(_schema.TableName).SelectCount();
            if (!string.IsNullOrEmpty(status))
                builder = builder.WhereEquals(_schema.StatusColumn, status);
            return SqliteStatementRunner.ScalarInt(connection, builder.Build());
        }
        var pending = CountByStatus(_schema.PendingStatus);
        var applied = CountByStatus(_schema.AppliedStatus);
        var dead = CountByStatus(_schema.DeadLetterStatus);
        var total = CountByStatus(null);
        var attemptsStatement = SqliteSql.Select()
            .From(_schema.TableName)
            .Select(SqliteSelectItem.Sum(_schema.AttemptsColumn, _schema.AttemptsColumn, coalesceZero: true))
            .Build();
        var attempts = SqliteStatementRunner.Query(connection, attemptsStatement,
            row => row.IsNull(0) ? 0 : row.Int32(0)).FirstOrDefault();
        var oldestStatement = SqliteSql.Select()
            .From(_schema.TableName)
            .Select(SqliteSelectItem.Aggregate("MIN", _schema.CreatedAtColumn, "oldest"))
            .WhereEquals(_schema.StatusColumn, _schema.PendingStatus)
            .Build();
        var oldest = SqliteStatementRunner.Query(connection, oldestStatement,
            row => row.NullableText(0)).FirstOrDefault();
        long lag = 0;
        if (!string.IsNullOrWhiteSpace(oldest)
            && DateTimeOffset.TryParse(oldest, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                out var created))
            lag = Math.Max(0L, (long)((now ?? Now()) - created).TotalMilliseconds);
        return new SqliteOutboxStats(pending, applied, dead, total, attempts, oldest, lag);
    }

    private DateTimeOffset Now() => (_options.UtcNow ?? PlatformClock.NowUtc)();

    private string NowIso() => PlatformClock.ToIso(Now());

    private void Initialize(string dbPath) => _options.Initialize?.Invoke(dbPath);

    private SQLiteConnection Open(string dbPath, bool readOnly)
        => _options.OpenConnection?.Invoke(dbPath, readOnly) ?? SqliteDatabase.Open(dbPath, readOnly);

    private static string Truncate(string? text, int max)
    {
        var limit = Math.Max(0, max);
        var value = text ?? string.Empty;
        return value.Length <= limit ? value : value[..limit];
    }
}
