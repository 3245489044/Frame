using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace UniversalWorkflowFramework.StorageFramework.Maintenance;

/// <summary>维护账本表名配置；列名固定为通用账本列，不包含业务域语义。</summary>
public sealed class SqliteMaintenanceLedgerSchema
{
    public string RunsTable { get; init; } = "maintenance_runs";
    public string DomainProgressTable { get; init; } = "maintenance_domain_progress";
    public string BatchesTable { get; init; } = "maintenance_batches";
}

/// <summary>维护运行记录：报告正文以 JSON 原样存储，便于宿主按自身模型反序列化。</summary>
public sealed record SqliteMaintenanceRunRecord(
    string RunId,
    string Status,
    bool DryRun,
    string? SnapshotId,
    string? Error,
    string StartedAtUtc,
    string? CompletedAtUtc,
    int Processed,
    int Changed,
    long BytesReclaimed,
    string ReportJson,
    string UpdatedAtUtc,
    string? PolicyDigest,
    bool SnapshotDiscarded,
    long ArchiveBytesWritten,
    long NetBytesReclaimed);

/// <summary>维护域进度记录：状态/时间保持原始字符串，由宿主负责枚举与时间解析口径。</summary>
public sealed record SqliteMaintenanceProgressRecord(
    string RunId,
    string DomainId,
    string? Status,
    string? Cursor,
    bool? BatchesComplete,
    int BatchCount,
    int Processed,
    int Changed,
    long BytesReclaimed,
    string? Error,
    string? UpdatedAtUtc);

/// <summary>维护批次记录：归档引用与指标以 JSON 原样存储，由宿主反序列化。</summary>
public sealed record SqliteMaintenanceBatchRecord(
    string RunId,
    string DomainId,
    int BatchNumber,
    bool Succeeded,
    bool DryRun,
    int Processed,
    int Changed,
    long BytesReclaimed,
    bool HasMore,
    string? Cursor,
    string? Note,
    string? Error,
    string? AtUtc,
    string? ArchivesJson,
    int Skipped,
    string? MetricsJson);

/// <summary>
/// 维护账本 SQLite 引擎：运行报告、域进度与批次结果的通用 CRUD；
/// 表名与 schema 校验回调由宿主注入，不包含 Agent/业务语义。
/// </summary>
public sealed class SqliteMaintenanceLedgerStore
{
    private readonly SqliteDatabaseProfile _profile;
    private readonly SqliteMaintenanceLedgerSchema _schema;
    private readonly Action<SQLiteConnection>? _validateSchema;

    public SqliteMaintenanceLedgerStore(
        string databasePath,
        SqliteMaintenanceLedgerSchema schema,
        Action<SQLiteConnection>? validateSchema = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("database path is empty", nameof(databasePath));
        _profile = new SqliteDatabaseProfile(databasePath);
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        _validateSchema = validateSchema;
        EnsureIdentifier(_schema.RunsTable);
        EnsureIdentifier(_schema.DomainProgressTable);
        EnsureIdentifier(_schema.BatchesTable);
    }

    public void SaveRun(SqliteMaintenanceRunRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.RunId))
            throw new ArgumentException("maintenance-run-id-empty", nameof(record));
        _profile.ExecuteInTransaction(connection =>
        {
            _validateSchema?.Invoke(connection);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT OR REPLACE INTO {_schema.RunsTable}(
                  run_id, status, dry_run, snapshot_id, error, started_at_utc, completed_at_utc,
                  processed, changed, bytes_reclaimed, report_json, updated_at_utc,
                  policy_digest, snapshot_discarded, archive_bytes_written, net_bytes_reclaimed)
                VALUES(@run, @status, @dry, @snapshot, @error, @started, @completed,
                       @processed, @changed, @bytes, @report, @updated,
                       @policy_digest, @snapshot_discarded, @archive_bytes, @net_bytes)
                """;
            command.Parameters.AddWithValue("@run", record.RunId);
            command.Parameters.AddWithValue("@status", record.Status);
            command.Parameters.AddWithValue("@dry", record.DryRun ? 1 : 0);
            command.Parameters.AddWithValue("@snapshot", (object?)record.SnapshotId ?? DBNull.Value);
            command.Parameters.AddWithValue("@error", (object?)record.Error ?? DBNull.Value);
            command.Parameters.AddWithValue("@started", record.StartedAtUtc);
            command.Parameters.AddWithValue("@completed", (object?)record.CompletedAtUtc ?? DBNull.Value);
            command.Parameters.AddWithValue("@processed", record.Processed);
            command.Parameters.AddWithValue("@changed", record.Changed);
            command.Parameters.AddWithValue("@bytes", record.BytesReclaimed);
            command.Parameters.AddWithValue("@report", record.ReportJson);
            command.Parameters.AddWithValue("@updated", record.UpdatedAtUtc);
            command.Parameters.AddWithValue("@policy_digest", (object?)record.PolicyDigest ?? DBNull.Value);
            command.Parameters.AddWithValue("@snapshot_discarded", record.SnapshotDiscarded ? 1 : 0);
            command.Parameters.AddWithValue("@archive_bytes", record.ArchiveBytesWritten);
            command.Parameters.AddWithValue("@net_bytes", record.NetBytesReclaimed);
            command.ExecuteNonQuery();
        });
    }

    public string? GetRunReportJson(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId)) return null;
        return _profile.Read(connection =>
        {
            _validateSchema?.Invoke(connection);
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT report_json FROM {_schema.RunsTable} WHERE run_id=@run LIMIT 1;";
            command.Parameters.AddWithValue("@run", runId);
            var raw = command.ExecuteScalar();
            return raw is null or DBNull ? null : Convert.ToString(raw, CultureInfo.InvariantCulture);
        });
    }

    public IReadOnlyList<string> ListRunReportJsons(int limit = 20)
    {
        var effective = Math.Clamp(limit, 1, 200);
        return _profile.Read(connection =>
        {
            _validateSchema?.Invoke(connection);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT report_json
                FROM {_schema.RunsTable}
                WHERE report_json IS NOT NULL AND report_json <> ''
                ORDER BY started_at_utc DESC
                LIMIT @limit
                """;
            command.Parameters.AddWithValue("@limit", effective);
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0)) list.Add(reader.GetString(0));
            }
            return list;
        });
    }

    public void SaveDomainProgress(SqliteMaintenanceProgressRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _profile.ExecuteInTransaction(connection =>
        {
            _validateSchema?.Invoke(connection);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT OR REPLACE INTO {_schema.DomainProgressTable}(
                  run_id, domain_id, status, cursor, batches_complete, batch_count,
                  processed, changed, bytes_reclaimed, error, updated_at_utc)
                VALUES(@run, @domain, @status, @cursor, @complete, @count,
                       @processed, @changed, @bytes, @error, @updated)
                """;
            command.Parameters.AddWithValue("@run", record.RunId);
            command.Parameters.AddWithValue("@domain", record.DomainId);
            command.Parameters.AddWithValue("@status", (object?)record.Status ?? DBNull.Value);
            command.Parameters.AddWithValue("@cursor", (object?)record.Cursor ?? DBNull.Value);
            command.Parameters.AddWithValue("@complete", record.BatchesComplete.HasValue
                ? (object)(record.BatchesComplete.Value ? 1 : 0)
                : DBNull.Value);
            command.Parameters.AddWithValue("@count", record.BatchCount);
            command.Parameters.AddWithValue("@processed", record.Processed);
            command.Parameters.AddWithValue("@changed", record.Changed);
            command.Parameters.AddWithValue("@bytes", record.BytesReclaimed);
            command.Parameters.AddWithValue("@error", (object?)record.Error ?? DBNull.Value);
            command.Parameters.AddWithValue("@updated", (object?)record.UpdatedAtUtc ?? DBNull.Value);
            command.ExecuteNonQuery();
        });
    }

    public SqliteMaintenanceProgressRecord? GetDomainProgress(string runId, string domainId)
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(domainId)) return null;
        return _profile.Read(connection =>
        {
            _validateSchema?.Invoke(connection);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT status, cursor, batches_complete, batch_count,
                       processed, changed, bytes_reclaimed, error, updated_at_utc
                FROM {_schema.DomainProgressTable}
                WHERE run_id=@run AND domain_id=@domain
                LIMIT 1
                """;
            command.Parameters.AddWithValue("@run", runId);
            command.Parameters.AddWithValue("@domain", domainId);
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            return new SqliteMaintenanceProgressRecord(
                runId,
                domainId,
                reader.IsDBNull(0) ? null : reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetInt32(2) != 0,
                reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                reader.IsDBNull(6) ? 0L : reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8));
        });
    }

    public void SaveBatch(SqliteMaintenanceBatchRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _profile.ExecuteInTransaction(connection =>
        {
            _validateSchema?.Invoke(connection);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT OR REPLACE INTO {_schema.BatchesTable}(
                  run_id, domain_id, batch_number, succeeded, dry_run, processed, changed,
                  bytes_reclaimed, has_more, cursor, note, error, at_utc, archive_refs_json,
                  skipped, metrics_json)
                VALUES(@run, @domain, @number, @ok, @dry, @processed, @changed,
                       @bytes, @more, @cursor, @note, @error, @at, @archives,
                       @skipped, @metrics)
                """;
            command.Parameters.AddWithValue("@run", record.RunId);
            command.Parameters.AddWithValue("@domain", record.DomainId);
            command.Parameters.AddWithValue("@number", record.BatchNumber);
            command.Parameters.AddWithValue("@ok", record.Succeeded ? 1 : 0);
            command.Parameters.AddWithValue("@dry", record.DryRun ? 1 : 0);
            command.Parameters.AddWithValue("@processed", record.Processed);
            command.Parameters.AddWithValue("@changed", record.Changed);
            command.Parameters.AddWithValue("@bytes", record.BytesReclaimed);
            command.Parameters.AddWithValue("@more", record.HasMore ? 1 : 0);
            command.Parameters.AddWithValue("@cursor", (object?)record.Cursor ?? DBNull.Value);
            command.Parameters.AddWithValue("@note", (object?)record.Note ?? DBNull.Value);
            command.Parameters.AddWithValue("@error", (object?)record.Error ?? DBNull.Value);
            command.Parameters.AddWithValue("@at", (object?)record.AtUtc ?? DBNull.Value);
            command.Parameters.AddWithValue("@archives", (object?)record.ArchivesJson ?? DBNull.Value);
            command.Parameters.AddWithValue("@skipped", record.Skipped);
            command.Parameters.AddWithValue("@metrics", (object?)record.MetricsJson ?? DBNull.Value);
            command.ExecuteNonQuery();
        });
    }

    public IReadOnlyList<SqliteMaintenanceBatchRecord> ListBatches(string runId, string? domainId = null)
    {
        if (string.IsNullOrWhiteSpace(runId)) return Array.Empty<SqliteMaintenanceBatchRecord>();
        return _profile.Read(connection =>
        {
            _validateSchema?.Invoke(connection);
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT run_id, domain_id, batch_number, succeeded, dry_run, processed, changed,
                       bytes_reclaimed, has_more, cursor, note, error, at_utc, archive_refs_json,
                       skipped, metrics_json
                FROM {_schema.BatchesTable}
                WHERE run_id=@run AND (@domain IS NULL OR domain_id=@domain)
                ORDER BY domain_id ASC, batch_number ASC
                """;
            command.Parameters.AddWithValue("@run", runId);
            command.Parameters.AddWithValue("@domain", string.IsNullOrWhiteSpace(domainId)
                ? DBNull.Value
                : domainId);
            var list = new List<SqliteMaintenanceBatchRecord>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SqliteMaintenanceBatchRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3) != 0,
                    reader.GetInt32(4) != 0,
                    reader.GetInt32(5),
                    reader.GetInt32(6),
                    reader.GetInt64(7),
                    reader.GetInt32(8) != 0,
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11),
                    reader.IsDBNull(12) ? null : reader.GetString(12),
                    reader.IsDBNull(13) ? null : reader.GetString(13),
                    reader.IsDBNull(14) ? 0 : reader.GetInt32(14),
                    reader.IsDBNull(15) ? null : reader.GetString(15)));
            }
            return list;
        });
    }

    private static void EnsureIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("table name is empty", nameof(value));
        foreach (var c in value)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_'))
                throw new ArgumentException("invalid table identifier: " + value, nameof(value));
        }
    }
}
