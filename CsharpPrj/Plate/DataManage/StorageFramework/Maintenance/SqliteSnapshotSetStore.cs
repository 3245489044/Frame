using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace UniversalWorkflowFramework.StorageFramework.Maintenance;

/// <summary>快照目标：命名 SQLite 数据库及其当前路径。</summary>
public sealed record SqliteSnapshotTarget(string Name, string LivePath, string? RelativePath = null)
{
    public string ResolveRelativePath()
        => string.IsNullOrWhiteSpace(RelativePath) ? Name + ".db" : RelativePath.Trim();
}

/// <summary>快照元数据（JSON 字段名保持与既有快照文件兼容）。</summary>
public sealed record SqliteSnapshotInfo(
    string SnapshotId,
    string RunId,
    string Label,
    DateTimeOffset CreatedAtUtc);

/// <summary>快照存储错误：Code 为通用机制错误码（invalid-request / not-found / corrupt / integrity-missing）。</summary>
public sealed class SqliteSnapshotSetException : Exception
{
    public SqliteSnapshotSetException(string code, string message) : base(message)
        => Code = code;

    public string Code { get; }
}

/// <summary>
/// 通用 SQLite 快照集合存储：在 snapshotRoot 下的 &lt;id&gt;/ 保存一组数据库的一致性副本与 snapshot.json；
/// 创建用 VACUUM INTO；恢复在清空连接池后回拷并清理 WAL/SHM。不包含任何业务库名。
/// </summary>
public sealed class SqliteSnapshotSetStore
{
    private static readonly Regex SafeId = new("^[A-Za-z0-9._-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions MetadataJson = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _snapshotRoot;
    private readonly IReadOnlyList<SqliteSnapshotTarget> _targets;
    private readonly IReadOnlyCollection<string>? _knownTargetNames;
    private readonly Func<DateTimeOffset> _clock;

    public SqliteSnapshotSetStore(
        string snapshotRoot,
        IReadOnlyList<SqliteSnapshotTarget> targets,
        Func<DateTimeOffset>? clock = null,
        IReadOnlyCollection<string>? knownTargetNames = null)
    {
        if (string.IsNullOrWhiteSpace(snapshotRoot))
            throw new ArgumentException("snapshot root is empty", nameof(snapshotRoot));
        _snapshotRoot = Path.GetFullPath(snapshotRoot);
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _knownTargetNames = knownTargetNames;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string SnapshotRoot => _snapshotRoot;

    public SqliteSnapshotInfo Create(string runId, string label, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("maintenance-run-id-empty", nameof(runId));
        cancellationToken.ThrowIfCancellationRequested();
        var createdAt = _clock();
        var snapshotId = "snap-" + createdAt.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
                         + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        var snapshot = new SqliteSnapshotInfo(
            snapshotId,
            runId,
            string.IsNullOrWhiteSpace(label) ? "maintenance" : label.Trim(),
            createdAt);

        var directory = Path.Combine(_snapshotRoot, snapshotId);
        Directory.CreateDirectory(directory);
        var files = new List<SnapshotFile>();
        try
        {
            foreach (var target in _targets)
            {
                if (string.IsNullOrWhiteSpace(target.Name) || string.IsNullOrWhiteSpace(target.LivePath)) continue;
                if (!File.Exists(target.LivePath)) continue;
                if (files.Any(f => string.Equals(f.Name, target.Name, StringComparison.OrdinalIgnoreCase))) continue;
                var relative = target.ResolveRelativePath();
                var destination = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
                var destinationDirectory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrWhiteSpace(destinationDirectory)) Directory.CreateDirectory(destinationDirectory!);
                BackupSqlite(target.LivePath, destination);
                files.Add(new SnapshotFile(target.Name, Path.GetFullPath(target.LivePath), relative));
            }
            var metadata = new SnapshotMetadata(snapshot, files);
            File.WriteAllText(
                Path.Combine(directory, "snapshot.json"),
                JsonSerializer.Serialize(metadata, MetadataJson),
                Encoding.UTF8);
            return snapshot;
        }
        catch
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
            throw;
        }
    }

    public void Restore(string snapshotId, CancellationToken cancellationToken = default)
    {
        var directory = ResolveSnapshotDirectory(snapshotId);
        cancellationToken.ThrowIfCancellationRequested();
        var metadataPath = Path.Combine(directory, "snapshot.json");
        if (!File.Exists(metadataPath))
            throw new SqliteSnapshotSetException("not-found", $"维护快照不存在：{snapshotId}");
        SnapshotMetadata? metadata;
        try
        {
            metadata = JsonSerializer.Deserialize<SnapshotMetadata>(File.ReadAllText(metadataPath, Encoding.UTF8), MetadataJson);
        }
        catch (JsonException)
        {
            metadata = null;
        }
        if (metadata is null || metadata.Files.Count == 0)
            throw new SqliteSnapshotSetException("corrupt", $"维护快照元数据无效：{snapshotId}");

        SQLiteConnection.ClearAllPools();
        foreach (var file in metadata.Files)
        {
            var snapshotFile = ResolveInside(directory, file.RelativePath);
            if (!File.Exists(snapshotFile))
                throw new SqliteSnapshotSetException("integrity-missing", $"快照文件缺失：{file.RelativePath}");
            cancellationToken.ThrowIfCancellationRequested();
            var target = ResolveLivePath(file.Name);
            var targetDirectory = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(targetDirectory)) Directory.CreateDirectory(targetDirectory!);
            DeleteSqliteWal(target);
            File.Copy(snapshotFile, target, overwrite: true);
            DeleteSqliteWal(target);
        }
    }

    public void Discard(string snapshotId)
    {
        var directory = ResolveSnapshotDirectory(snapshotId);
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private string ResolveSnapshotDirectory(string snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId) || !SafeId.IsMatch(snapshotId) || snapshotId is "." or "..")
            throw new SqliteSnapshotSetException("invalid-request", $"非法快照 ID：{snapshotId}");
        return Path.Combine(_snapshotRoot, snapshotId);
    }

    private string ResolveLivePath(string name)
    {
        var target = _targets.FirstOrDefault(t =>
            string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            if (_knownTargetNames is not null
                && !_knownTargetNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new SqliteSnapshotSetException("corrupt", $"未知快照文件标识：{name}");
            throw new SqliteSnapshotSetException("invalid-request", $"快照包含 {name}.db，但未提供 {name}.db 路径。");
        }
        return Path.GetFullPath(target.LivePath);
    }

    private static string ResolveInside(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath)
            || relativePath.Contains("..", StringComparison.Ordinal))
            throw new SqliteSnapshotSetException("corrupt", $"快照相对路径非法：{relativePath}");
        var fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new SqliteSnapshotSetException("corrupt", $"快照路径越界：{relativePath}");
        return fullPath;
    }

    private static void BackupSqlite(string sourcePath, string destinationPath)
    {
        if (File.Exists(destinationPath)) File.Delete(destinationPath);
        // 备份沿用非默认策略：Pooling=false，不切换 WAL/外键，避免改动源库 journal 模式与连接池状态。
        using var connection = SqliteConnectionFactory.Open(sourcePath, new SqliteOpenOptions
        {
            ReadOnly = false,
            Pooling = false,
            EnableWal = false,
            ForeignKeys = false,
            EnsureDirectory = false,
        });
        using var command = connection.CreateCommand();
        var escaped = destinationPath.Replace("'", "''", StringComparison.Ordinal);
        command.CommandText = "VACUUM INTO '" + escaped + "';";
        command.ExecuteNonQuery();
    }

    private static void DeleteSqliteWal(string dbPath)
    {
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var path = dbPath + suffix;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    public sealed record SnapshotMetadata(SqliteSnapshotInfo Snapshot, List<SnapshotFile> Files);

    public sealed record SnapshotFile(string Name, string SourcePath, string RelativePath);
}
