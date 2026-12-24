using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>投影状态表结构描述：表名/列名/默认状态全部由调用方注入。</summary>
public sealed class SqliteProjectionStateSchema
{
    public string Table { get; init; } = "projection_state";
    public string ScopeColumn { get; init; } = "task_key";
    public string NameColumn { get; init; } = "projection_name";
    public string VersionColumn { get; init; } = "projection_version";
    public string StatusColumn { get; init; } = "status";
    public string WatermarkColumn { get; init; } = "last_seq";
    public string ErrorColumn { get; init; } = "last_error";
    public string AttemptsColumn { get; init; } = "attempts";
    public string UpdatedAtColumn { get; init; } = "updated_at_utc";
    public string DefaultStatus { get; init; } = "pending";
    public int DefaultVersion { get; init; } = 1;
}

public sealed record SqliteProjectionStateRow(
    string ScopeKey,
    string ProjectionName,
    int ProjectionVersion,
    string Status,
    long Watermark,
    string? LastError,
    int Attempts,
    DateTimeOffset? UpdatedAtUtc);

/// <summary>通用投影/水位状态存储：每个 (scopeKey, projectionName) 一行，支持 Get/Save。</summary>
public sealed class SqliteProjectionStateEngine
{
    private readonly SqliteDatabaseProfile _database;
    private readonly SqliteProjectionStateSchema _schema;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly bool _initialize;

    public SqliteProjectionStateEngine(
        SqliteDatabaseProfile database,
        SqliteProjectionStateSchema? schema = null,
        Func<DateTimeOffset>? utcNow = null,
        bool initialize = false)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _schema = schema ?? new SqliteProjectionStateSchema();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _initialize = initialize;
    }

    public SqliteProjectionStateSchema Schema => _schema;

    public SqliteProjectionStateRow? Get(string scopeKey, string projectionName)
    {
        if (string.IsNullOrWhiteSpace(scopeKey) || string.IsNullOrWhiteSpace(projectionName)) return null;
        if (_initialize) _database.EnsureInitialized();
        return _database.Read(connection =>
        {
            var statement = new SqliteSelectBuilder()
                .From(_schema.Table)
                .Select(_schema.VersionColumn, _schema.VersionColumn)
                .Select(_schema.StatusColumn, _schema.StatusColumn)
                .Select(_schema.WatermarkColumn, _schema.WatermarkColumn)
                .Select(_schema.ErrorColumn, _schema.ErrorColumn)
                .Select(_schema.AttemptsColumn, _schema.AttemptsColumn)
                .Select(_schema.UpdatedAtColumn, _schema.UpdatedAtColumn)
                .WhereEquals(_schema.ScopeColumn, scopeKey)
                .WhereEquals(_schema.NameColumn, projectionName)
                .Limit(1)
                .Build();
            var rows = SqliteStatementExecutor.Query(connection, statement, row =>
            {
                var updatedText = row.NullableText(5);
                DateTimeOffset? updated = null;
                if (updatedText is not null
                    && DateTimeOffset.TryParse(updatedText, CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var parsed))
                    updated = parsed;
                return new SqliteProjectionStateRow(
                    ScopeKey: scopeKey,
                    ProjectionName: projectionName,
                    ProjectionVersion: row.IsNull(0) ? _schema.DefaultVersion : row.Int32(0),
                    Status: row.IsNull(1) ? _schema.DefaultStatus : row.Text(1),
                    Watermark: row.IsNull(2) ? 0 : row.Long(2),
                    LastError: row.NullableText(3),
                    Attempts: row.IsNull(4) ? 0 : row.Int32(4),
                    UpdatedAtUtc: updated);
            });
            return rows.Count == 0 ? null : rows[0];
        });
    }

    public void Save(SqliteProjectionStateRow state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (string.IsNullOrWhiteSpace(state.ScopeKey) || string.IsNullOrWhiteSpace(state.ProjectionName))
            throw new ArgumentException("projection state key empty");
        var now = state.UpdatedAtUtc ?? _utcNow();
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [_schema.ScopeColumn] = state.ScopeKey,
            [_schema.NameColumn] = state.ProjectionName,
            [_schema.VersionColumn] = state.ProjectionVersion,
            [_schema.StatusColumn] = state.Status,
            [_schema.WatermarkColumn] = state.Watermark,
            [_schema.ErrorColumn] = state.LastError,
            [_schema.AttemptsColumn] = state.Attempts,
            [_schema.UpdatedAtColumn] = now.ToString("o", CultureInfo.InvariantCulture),
        };
        var keys = new[] { _schema.ScopeColumn, _schema.NameColumn };
        var updates = new[]
        {
            _schema.VersionColumn, _schema.StatusColumn, _schema.WatermarkColumn,
            _schema.ErrorColumn, _schema.AttemptsColumn, _schema.UpdatedAtColumn,
        };
        _database.ExecuteInTransaction(connection =>
        {
            SqliteWriteCommands.Upsert(connection, _schema.Table, values, keys, updates);
        }, _initialize);
    }
}
