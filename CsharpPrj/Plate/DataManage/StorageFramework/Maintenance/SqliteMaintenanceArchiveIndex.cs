using System;
using System.Collections.Generic;
using System.Data.SQLite;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace UniversalWorkflowFramework.StorageFramework.Maintenance;

/// <summary>归档索引行：内容寻址归档文件元数据，表名由宿主注入。</summary>
public sealed record MaintenanceArchiveIndexRow(
    string ArchiveId,
    string RunId,
    string DomainId,
    int BatchNumber,
    string Key,
    string Digest,
    string RelativePath,
    long OriginalBytes,
    long CompressedBytes,
    string ContentType);

/// <summary>
/// 维护归档索引 SQLite 存储：只负责归档元数据的插入与按 run/domain 查询；
/// 表名与 schema 校验回调由宿主提供，不包含任何业务表名。
/// </summary>
public sealed class SqliteMaintenanceArchiveIndex
{
    private readonly SqliteDatabaseProfile _profile;
    private readonly string _table;
    private readonly Action<SQLiteConnection>? _validateSchema;

    public SqliteMaintenanceArchiveIndex(
        string databasePath,
        string table,
        Action<SQLiteConnection>? validateSchema = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("database path is empty", nameof(databasePath));
        if (string.IsNullOrWhiteSpace(table))
            throw new ArgumentException("archive table is empty", nameof(table));
        _profile = new SqliteDatabaseProfile(databasePath);
        _table = table.Trim();
        foreach (var c in _table)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_'))
                throw new ArgumentException("invalid archive table identifier: " + table, nameof(table));
        }
        _validateSchema = validateSchema;
    }

    public string Table => _table;

    public void Insert(MaintenanceArchiveIndexRow row, string createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (string.IsNullOrWhiteSpace(createdAtUtc))
            throw new ArgumentException("createdAtUtc is empty", nameof(createdAtUtc));
        _profile.ExecuteInTransaction(connection =>
        {
            _validateSchema?.Invoke(connection);
            var command = connection.CreateCommand();
            command.CommandText = $"""
                INSERT OR IGNORE INTO {_table}(
                  archive_id, run_id, domain_id, batch_number, item_key, digest, relative_path,
                  original_bytes, compressed_bytes, content_type, created_at_utc)
                VALUES(@id, @run, @domain, @batch, @key, @digest, @path,
                       @original, @compressed, @type, @at);
                """;
            command.Parameters.AddWithValue("@id", row.ArchiveId);
            command.Parameters.AddWithValue("@run", row.RunId);
            command.Parameters.AddWithValue("@domain", row.DomainId);
            command.Parameters.AddWithValue("@batch", row.BatchNumber);
            command.Parameters.AddWithValue("@key", row.Key);
            command.Parameters.AddWithValue("@digest", row.Digest);
            command.Parameters.AddWithValue("@path", row.RelativePath);
            command.Parameters.AddWithValue("@original", row.OriginalBytes);
            command.Parameters.AddWithValue("@compressed", row.CompressedBytes);
            command.Parameters.AddWithValue("@type", row.ContentType);
            command.Parameters.AddWithValue("@at", createdAtUtc);
            command.ExecuteNonQuery();
        });
    }

    public IReadOnlyList<MaintenanceArchiveIndexRow> List(string? runId = null, string? domainId = null)
    {
        if (!_profile.Exists) return Array.Empty<MaintenanceArchiveIndexRow>();
        return _profile.Read(connection =>
        {
            _validateSchema?.Invoke(connection);
            var list = new List<MaintenanceArchiveIndexRow>();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT archive_id, run_id, domain_id, batch_number, item_key, digest, relative_path,
                       original_bytes, compressed_bytes, content_type
                FROM {_table}
                WHERE (@run IS NULL OR run_id=@run)
                  AND (@domain IS NULL OR domain_id=@domain)
                ORDER BY created_at_utc ASC, archive_id ASC;
                """;
            command.Parameters.AddWithValue("@run", string.IsNullOrWhiteSpace(runId) ? DBNull.Value : runId.Trim());
            command.Parameters.AddWithValue("@domain", string.IsNullOrWhiteSpace(domainId) ? DBNull.Value : domainId.Trim());
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new MaintenanceArchiveIndexRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetInt64(7),
                    reader.GetInt64(8),
                    reader.IsDBNull(9) ? "application/jsonl" : reader.GetString(9)));
            }
            return list;
        });
    }
}
