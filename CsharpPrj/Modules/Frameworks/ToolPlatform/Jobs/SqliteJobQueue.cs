using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>持久化作业队列表结构映射：表名/列名与状态词全部可注入，默认词汇复用 WorkQueueStatus。</summary>
public sealed record JobQueueSchema
{
    public required string TableName { get; init; }
    public string JobIdColumn { get; init; } = "job_id";
    public string? IdempotencyKeyColumn { get; init; } = "idempotency_key";
    public string StatusColumn { get; init; } = "status";
    public string AttemptsColumn { get; init; } = "attempts";
    public string MaxAttemptsColumn { get; init; } = "max_attempts";
    public string NextAttemptAtColumn { get; init; } = "next_attempt_at_utc";
    public string LeaseUntilColumn { get; init; } = "lease_until_utc";
    public string LastErrorColumn { get; init; } = "last_error";
    public string ResultDigestColumn { get; init; } = "result_digest";
    public string ResultJsonColumn { get; init; } = "result_json";
    public string CreatedAtColumn { get; init; } = "created_at_utc";
    public string UpdatedAtColumn { get; init; } = "updated_at_utc";
    public IReadOnlyList<string> ExtraColumns { get; init; } = Array.Empty<string>();
    public string PendingStatus { get; init; } = WorkQueueStatus.Pending;
    public string RunningStatus { get; init; } = WorkQueueStatus.Running;
    public string SucceededStatus { get; init; } = WorkQueueStatus.Succeeded;
    public string FailedStatus { get; init; } = WorkQueueStatus.Failed;
    public string DeadLetterStatus { get; init; } = WorkQueueStatus.DeadLetter;
}

public sealed record SqliteJobQueueOptions<TJob>
{
    public required JobQueueSchema Schema { get; init; }
    public required Func<IReadOnlyDictionary<string, object?>, TJob> ReadJob { get; init; }
    public Func<string, bool, SQLiteConnection>? OpenConnection { get; init; }
    public Action<string>? Initialize { get; init; }
    public Func<DateTimeOffset>? UtcNow { get; init; }
    public Action<SQLiteConnection, TJob>? OnClaimed { get; init; }
    public Action<SQLiteConnection, TJob>? OnCompleted { get; init; }
}

public sealed record JobEnqueueSpec(
    string JobId,
    int MaxAttempts,
    string? IdempotencyKey = null,
    IReadOnlyDictionary<string, object?>? ExtraValues = null);

public sealed record JobQueueCounts(
    int Pending,
    int Running,
    int Succeeded,
    int Failed,
    int DeadLetter,
    int Total);

public sealed record JobQueueHealth(JobQueueCounts Counts, int StaleLease);

public sealed record JobFailOutcome(bool Applied, bool DeadLettered);

public sealed record JobReclaimResult<TJob>(
    int Reclaimed,
    int DeadLettered,
    IReadOnlyList<TJob> ReclaimedJobs);

/// <summary>
/// SQLite 事务作业队列：幂等入队、租约认领、过期回收、成功/失败退避/死信、死信重排与统计。
/// 仅承载通用列与状态机；载荷列、DTO 映射、初始化与观测由 options 注入。
/// </summary>
public sealed class SqliteJobQueue<TJob>
{
    private const int DefaultMaxAttempts = 3;

    private readonly SqliteJobQueueOptions<TJob> _options;
    private readonly JobQueueSchema _schema;
    private readonly IReadOnlyList<string> _selectColumns;

    public SqliteJobQueue(SqliteJobQueueOptions<TJob> options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _schema = options.Schema ?? throw new ArgumentException("job_queue_schema_required", nameof(options));
        if (string.IsNullOrWhiteSpace(_schema.TableName))
            throw new ArgumentException("job_queue_table_required", nameof(options));
        _selectColumns = BuildSelectColumns(_schema);
    }

    public bool Enqueue(string dbPath, JobEnqueueSpec spec, Action<SQLiteConnection>? onInserted = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return false;
        if (string.IsNullOrWhiteSpace(spec.JobId)) return false;
        Initialize(dbPath);
        var now = NowIso();
        using var connection = Open(dbPath, readOnly: false);
        var inserted = false;
        SqliteDatabase.InImmediateTransaction(connection, () =>
        {
            var insert = new SqliteInsertBuilder()
                .Into(_schema.TableName)
                .OrIgnore()
                .Value(_schema.JobIdColumn, spec.JobId);
            if (!string.IsNullOrWhiteSpace(_schema.IdempotencyKeyColumn))
                insert = insert.Value(_schema.IdempotencyKeyColumn!, spec.IdempotencyKey);
            insert = insert
                .Value(_schema.StatusColumn, _schema.PendingStatus)
                .Value(_schema.AttemptsColumn, 0)
                .Value(_schema.MaxAttemptsColumn, Math.Max(1, spec.MaxAttempts))
                .Value(_schema.NextAttemptAtColumn, null)
                .Value(_schema.LeaseUntilColumn, null)
                .Value(_schema.LastErrorColumn, null)
                .Value(_schema.ResultDigestColumn, null)
                .Value(_schema.ResultJsonColumn, null)
                .Value(_schema.CreatedAtColumn, now)
                .Value(_schema.UpdatedAtColumn, now);
            foreach (var column in _schema.ExtraColumns)
            {
                object? value = null;
                spec.ExtraValues?.TryGetValue(column, out value);
                insert = insert.Value(column, value);
            }
            inserted = SqliteStatementRunner.Execute(connection, insert.Build()) > 0;
            if (inserted) onInserted?.Invoke(connection);
        });
        return inserted;
    }

    public TJob? ClaimNext(
        string dbPath,
        int leaseSeconds = 120,
        bool reclaimExpired = true,
        Action<SQLiteConnection, TJob>? onClaimed = null)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return null;
        Initialize(dbPath);
        var now = Now();
        var nowText = PlatformClock.ToIso(now);
        var leaseText = PlatformClock.ToIso(now.AddSeconds(Math.Max(10, leaseSeconds)));
        if (reclaimExpired) ReclaimExpired(dbPath, now);
        using var connection = Open(dbPath, readOnly: false);
        TJob? claimed = default;
        SqliteDatabase.InImmediateTransaction(connection, () =>
        {
            var select = SqliteSql.Select()
                .From(_schema.TableName)
                .Select(_schema.JobIdColumn, _schema.JobIdColumn)
                .Where(SqliteWhere.In(SqliteExpression.Column(_schema.StatusColumn),
                    _schema.PendingStatus, _schema.FailedStatus))
                .WhereAny(
                    SqliteWhere.Eq(_schema.NextAttemptAtColumn, null),
                    SqliteWhere.Eq(_schema.NextAttemptAtColumn, string.Empty),
                    SqliteWhere.Lte(_schema.NextAttemptAtColumn, nowText))
                .OrderBy(_schema.CreatedAtColumn)
                .OrderBy(_schema.JobIdColumn)
                .Limit(1)
                .Build();
            var jobId = SqliteStatementRunner.QueryRows(connection, select)
                .Select(row => row.IsNull(_schema.JobIdColumn) ? null : row.Text(_schema.JobIdColumn))
                .FirstOrDefault();
            if (string.IsNullOrWhiteSpace(jobId)) return;
            var update = new SqliteUpdateBuilder()
                .Update(_schema.TableName)
                .Set(SqliteAssignment.Value(_schema.StatusColumn, _schema.RunningStatus))
                .Set(SqliteAssignment.Increment(_schema.AttemptsColumn, 1))
                .Set(SqliteAssignment.Value(_schema.LeaseUntilColumn, leaseText))
                .Set(SqliteAssignment.Value(_schema.UpdatedAtColumn, nowText))
                .Set(SqliteAssignment.Value(_schema.LastErrorColumn, null))
                .WhereEquals(_schema.JobIdColumn, jobId)
                .Where(SqliteWhere.In(SqliteExpression.Column(_schema.StatusColumn),
                    _schema.PendingStatus, _schema.FailedStatus))
                .Build();
            if (SqliteStatementRunner.Execute(connection, update) == 0) return;
            var claimedJob = ReadByJobId(connection, jobId!);
            claimed = claimedJob;
            _options.OnClaimed?.Invoke(connection, claimedJob);
            onClaimed?.Invoke(connection, claimedJob);
        });
        return claimed;
    }

    public int RequeueDeadLetters(string dbPath, int limit = 100)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return 0;
        Initialize(dbPath);
        var nowText = NowIso();
        var requeued = 0;
        using var connection = Open(dbPath, readOnly: false);
        SqliteDatabase.InImmediateTransaction(connection, () =>
        {
            var select = SqliteSql.Select()
                .From(_schema.TableName)
                .Select(_schema.JobIdColumn, _schema.JobIdColumn)
                .WhereEquals(_schema.StatusColumn, _schema.DeadLetterStatus)
                .OrderBy(_schema.JobIdColumn)
                .Limit(Math.Clamp(limit <= 0 ? 100 : limit, 1, 1000))
                .Build();
            var ids = SqliteStatementRunner.QueryRows(connection, select)
                .Select(row => row.IsNull(_schema.JobIdColumn) ? string.Empty : row.Text(_schema.JobIdColumn))
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToList();
            foreach (var jobId in ids)
            {
                var update = new SqliteUpdateBuilder()
                    .Update(_schema.TableName)
                    .Set(SqliteAssignment.Value(_schema.StatusColumn, _schema.PendingStatus))
                    .Set(SqliteAssignment.Value(_schema.AttemptsColumn, 0))
                    .Set(SqliteAssignment.Value(_schema.LeaseUntilColumn, null))
                    .Set(SqliteAssignment.Value(_schema.NextAttemptAtColumn, nowText))
                    .Set(SqliteAssignment.Value(_schema.UpdatedAtColumn, nowText))
                    .WhereEquals(_schema.JobIdColumn, jobId)
                    .WhereEquals(_schema.StatusColumn, _schema.DeadLetterStatus)
                    .Build();
                if (SqliteStatementRunner.Execute(connection, update) > 0) requeued++;
            }
        });
        return requeued;
    }

    public JobReclaimResult<TJob> ReclaimExpired(string dbPath, DateTimeOffset? now = null, int limit = 200)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            return new JobReclaimResult<TJob>(0, 0, Array.Empty<TJob>());
        Initialize(dbPath);
        var nowValue = now ?? Now();
        var nowText = PlatformClock.ToIso(nowValue);
        var reclaimed = 0;
        var dead = 0;
        var jobs = new List<TJob>();
        using var connection = Open(dbPath, readOnly: false);
        SqliteDatabase.InImmediateTransaction(connection, () =>
        {
            var select = SelectAll()
                .WhereEquals(_schema.StatusColumn, _schema.RunningStatus)
                .Where(SqliteWhere.NotEq(_schema.LeaseUntilColumn, null))
                .Where(_schema.LeaseUntilColumn, SqliteCompare.NotEqual, string.Empty)
                .Where(SqliteWhere.Lte(_schema.LeaseUntilColumn, nowText))
                .OrderBy(_schema.JobIdColumn)
                .Limit(Math.Clamp(limit, 1, 1000))
                .Build();
            var expired = SqliteStatementRunner.QueryRows(connection, select).ToList();
            foreach (var row in expired)
            {
                var jobId = row.IsNull(_schema.JobIdColumn) ? string.Empty : row.Text(_schema.JobIdColumn);
                if (string.IsNullOrWhiteSpace(jobId)) continue;
                var attempts = row.IsNull(_schema.AttemptsColumn) ? 0 : row.Int32(_schema.AttemptsColumn);
                var maxAttempts = row.IsNull(_schema.MaxAttemptsColumn)
                    ? DefaultMaxAttempts
                    : row.Int32(_schema.MaxAttemptsColumn);
                var isDead = WorkQueuePolicy.IsDeadLetter(attempts, maxAttempts);
                var update = new SqliteUpdateBuilder()
                    .Update(_schema.TableName)
                    .Set(SqliteAssignment.Value(_schema.StatusColumn,
                        isDead ? _schema.DeadLetterStatus : _schema.FailedStatus))
                    .Set(SqliteAssignment.Value(_schema.NextAttemptAtColumn, nowText))
                    .Set(SqliteAssignment.Value(_schema.LeaseUntilColumn, null))
                    .Set(SqliteAssignment.Coalesce(_schema.LastErrorColumn, "lease_expired"))
                    .Set(SqliteAssignment.Value(_schema.UpdatedAtColumn, nowText))
                    .WhereEquals(_schema.JobIdColumn, jobId)
                    .WhereEquals(_schema.StatusColumn, _schema.RunningStatus)
                    .Build();
                if (SqliteStatementRunner.Execute(connection, update) <= 0) continue;
                reclaimed++;
                if (isDead) dead++;
                jobs.Add(_options.ReadJob(row));
            }
        });
        return new JobReclaimResult<TJob>(reclaimed, dead, jobs);
    }

    public bool Complete(
        string dbPath,
        string jobId,
        string? resultDigest,
        string? resultJson,
        string? leaseUntilUtc = null,
        Action<SQLiteConnection, TJob>? onCompleted = null)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || string.IsNullOrWhiteSpace(jobId)) return false;
        Initialize(dbPath);
        var now = NowIso();
        using var connection = Open(dbPath, readOnly: false);
        var update = new SqliteUpdateBuilder()
            .Update(_schema.TableName)
            .Set(SqliteAssignment.Value(_schema.StatusColumn, _schema.SucceededStatus))
            .Set(SqliteAssignment.Value(_schema.LeaseUntilColumn, null))
            .Set(SqliteAssignment.Value(_schema.NextAttemptAtColumn, null))
            .Set(SqliteAssignment.Value(_schema.LastErrorColumn, null))
            .Set(SqliteAssignment.Value(_schema.ResultDigestColumn, NullIfEmpty(resultDigest)))
            .Set(SqliteAssignment.Value(_schema.ResultJsonColumn, NullIfEmpty(resultJson)))
            .Set(SqliteAssignment.Value(_schema.UpdatedAtColumn, now))
            .WhereEquals(_schema.JobIdColumn, jobId)
            .WhereEquals(_schema.StatusColumn, _schema.RunningStatus);
        if (!string.IsNullOrWhiteSpace(leaseUntilUtc))
            update.WhereEquals(_schema.LeaseUntilColumn, leaseUntilUtc);
        var statement = update.Build();
        var updated = false;
        SqliteDatabase.InImmediateTransaction(connection, () =>
        {
            updated = SqliteStatementRunner.Execute(connection, statement) > 0;
            if (!updated) return;
            var job = ReadByJobId(connection, jobId);
            _options.OnCompleted?.Invoke(connection, job);
            onCompleted?.Invoke(connection, job);
        });
        return updated;
    }

    public JobFailOutcome FailOrRetry(
        string dbPath,
        string jobId,
        string? error,
        int baseBackoffSeconds = WorkBackoffPolicy.DefaultBaseSeconds,
        string? leaseUntilUtc = null)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || string.IsNullOrWhiteSpace(jobId))
            return new JobFailOutcome(false, false);
        Initialize(dbPath);
        var now = Now();
        var nowText = PlatformClock.ToIso(now);
        using var connection = Open(dbPath, readOnly: false);
        var dead = false;
        var applied = false;
        SqliteDatabase.InImmediateTransaction(connection, () =>
        {
            var select = SqliteSql.Select()
                .From(_schema.TableName)
                .Select(_schema.AttemptsColumn, _schema.AttemptsColumn)
                .Select(_schema.MaxAttemptsColumn, _schema.MaxAttemptsColumn)
                .Select(_schema.StatusColumn, _schema.StatusColumn)
                .Select(_schema.LeaseUntilColumn, _schema.LeaseUntilColumn)
                .WhereEquals(_schema.JobIdColumn, jobId)
                .Limit(1)
                .Build();
            var state = SqliteStatementRunner.QueryRows(connection, select).Select(row => (
                Found: true,
                Attempts: row.IsNull(_schema.AttemptsColumn) ? 0 : row.Int32(_schema.AttemptsColumn),
                MaxAttempts: row.IsNull(_schema.MaxAttemptsColumn)
                    ? DefaultMaxAttempts
                    : row.Int32(_schema.MaxAttemptsColumn),
                Status: row.IsNull(_schema.StatusColumn) ? string.Empty : row.Text(_schema.StatusColumn),
                LeaseUntil: row.NullableText(_schema.LeaseUntilColumn))).FirstOrDefault();
            if (!state.Found) return;
            if (!string.Equals(state.Status, _schema.RunningStatus, StringComparison.Ordinal)) return;
            if (!string.IsNullOrWhiteSpace(leaseUntilUtc)
                && !string.Equals(state.LeaseUntil, leaseUntilUtc, StringComparison.Ordinal))
                return;
            dead = WorkQueuePolicy.IsDeadLetter(state.Attempts, state.MaxAttempts);
            var next = WorkQueuePolicy.NextAttemptAtUtc(now, state.Attempts, state.MaxAttempts, baseBackoffSeconds);
            var update = new SqliteUpdateBuilder()
                .Update(_schema.TableName)
                .Set(SqliteAssignment.Value(_schema.StatusColumn,
                    dead ? _schema.DeadLetterStatus : _schema.FailedStatus))
                .Set(SqliteAssignment.Value(_schema.LeaseUntilColumn, null))
                .Set(SqliteAssignment.Value(_schema.NextAttemptAtColumn, next))
                .Set(SqliteAssignment.Value(_schema.LastErrorColumn, NullIfEmpty(error)))
                .Set(SqliteAssignment.Value(_schema.UpdatedAtColumn, nowText))
                .WhereEquals(_schema.JobIdColumn, jobId)
                .WhereEquals(_schema.StatusColumn, _schema.RunningStatus);
            if (!string.IsNullOrWhiteSpace(leaseUntilUtc))
                update.WhereEquals(_schema.LeaseUntilColumn, leaseUntilUtc);
            applied = SqliteStatementRunner.Execute(connection, update.Build()) > 0;
        });
        return new JobFailOutcome(applied, applied && dead);
    }

    public IReadOnlyList<TJob> List(string dbPath, string? status = null, int limit = 50)
    {
        var result = new List<TJob>();
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return result;
        Initialize(dbPath);
        using var connection = Open(dbPath, readOnly: true);
        var builder = SelectAll();
        if (!string.IsNullOrWhiteSpace(status)) builder = builder.WhereEquals(_schema.StatusColumn, status);
        var statement = builder
            .OrderBy(_schema.CreatedAtColumn, descending: true)
            .OrderBy(_schema.JobIdColumn, descending: true)
            .Limit(Math.Clamp(limit, 1, 1000))
            .Build();
        foreach (var row in SqliteStatementRunner.QueryRows(connection, statement))
            result.Add(_options.ReadJob(row));
        return result;
    }

    public JobQueueCounts Counts(string dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            return new JobQueueCounts(0, 0, 0, 0, 0, 0);
        Initialize(dbPath);
        using var connection = Open(dbPath, readOnly: true);
        int Count(string status)
        {
            var statement = SqliteSql.Select()
                .From(_schema.TableName)
                .SelectCount()
                .WhereEquals(_schema.StatusColumn, status)
                .Build();
            return SqliteStatementRunner.ScalarInt(connection, statement);
        }
        var pending = Count(_schema.PendingStatus);
        var running = Count(_schema.RunningStatus);
        var succeeded = Count(_schema.SucceededStatus);
        var failed = Count(_schema.FailedStatus);
        var dead = Count(_schema.DeadLetterStatus);
        return new JobQueueCounts(pending, running, succeeded, failed, dead,
            pending + running + succeeded + failed + dead);
    }

    public JobQueueHealth GetHealth(string dbPath, DateTimeOffset? now = null)
    {
        var counts = Counts(dbPath);
        var staleLease = 0;
        if (!string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath))
        {
            try
            {
                Initialize(dbPath);
                using var connection = Open(dbPath, readOnly: true);
                var statement = SqliteSql.Select()
                    .From(_schema.TableName)
                    .Select(_schema.LeaseUntilColumn, _schema.LeaseUntilColumn)
                    .WhereEquals(_schema.StatusColumn, _schema.RunningStatus)
                    .Limit(1000)
                    .Build();
                var nowValue = now ?? Now();
                foreach (var row in SqliteStatementRunner.QueryRows(connection, statement))
                {
                    var lease = row.NullableText(_schema.LeaseUntilColumn);
                    if (string.IsNullOrWhiteSpace(lease)) continue;
                    if (DateTimeOffset.TryParse(lease, CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out var leaseUntil)
                        && leaseUntil <= nowValue)
                        staleLease++;
                }
            }
            catch
            {
                staleLease = 0;
            }
        }
        return new JobQueueHealth(counts, staleLease);
    }

    private TJob ReadByJobId(SQLiteConnection connection, string jobId)
    {
        var statement = SelectAll()
            .WhereEquals(_schema.JobIdColumn, jobId)
            .Limit(1)
            .Build();
        var rows = SqliteStatementRunner.QueryRows(connection, statement);
        return rows.Count > 0 ? _options.ReadJob(rows[0]) : throw new InvalidOperationException("job-missing:" + jobId);
    }

    private SqliteSelectBuilder SelectAll()
    {
        var builder = SqliteSql.Select().From(_schema.TableName);
        foreach (var column in _selectColumns)
            builder = builder.Select(column, column);
        return builder;
    }

    private static IReadOnlyList<string> BuildSelectColumns(JobQueueSchema schema)
    {
        var columns = new List<string>
        {
            schema.JobIdColumn,
            schema.StatusColumn,
            schema.AttemptsColumn,
            schema.MaxAttemptsColumn,
            schema.NextAttemptAtColumn,
            schema.LeaseUntilColumn,
            schema.LastErrorColumn,
            schema.ResultDigestColumn,
            schema.ResultJsonColumn,
            schema.CreatedAtColumn,
            schema.UpdatedAtColumn,
        };
        if (!string.IsNullOrWhiteSpace(schema.IdempotencyKeyColumn))
            columns.Add(schema.IdempotencyKeyColumn!);
        columns.AddRange(schema.ExtraColumns);
        return columns.Distinct(StringComparer.Ordinal).ToList();
    }

    private DateTimeOffset Now() => (_options.UtcNow ?? PlatformClock.NowUtc)();

    private string NowIso() => PlatformClock.ToIso(Now());

    private void Initialize(string dbPath) => _options.Initialize?.Invoke(dbPath);

    private SQLiteConnection Open(string dbPath, bool readOnly)
        => _options.OpenConnection?.Invoke(dbPath, readOnly) ?? SqliteDatabase.Open(dbPath, readOnly);

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
