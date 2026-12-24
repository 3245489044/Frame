using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UniversalWorkflowFramework.StorageFramework.Sqlite;

namespace Modules.Frameworks.ToolPlatform;

public sealed record SqliteMigrationResource(int Version, string Name, string Sql);

public sealed class SqliteMigrationOptions
{
    public required Assembly ResourceAssembly { get; init; }
    public required string ResourcePrefix { get; init; }
    public required string MigrationsTable { get; init; }
    public string VersionColumn { get; init; } = "version";
    public string AppliedAtColumn { get; init; } = "applied_at";
    public string NoteColumn { get; init; } = "note";

    public string? MetaTable { get; init; }
    public string MetaKeyColumn { get; init; } = "key";
    public string MetaValueColumn { get; init; } = "value";
    public string RepairedAtMetaKey { get; init; } = "schema_repaired_at";
    public string RepairsMetaKey { get; init; } = "schema_repairs";

    public string IntegrityErrorPrefix { get; init; } = "sqlite-schema-integrity";
    public Func<string, bool, SQLiteConnection>? OpenConnection { get; init; }
}

/// <summary>
/// SQLite 内嵌资源迁移执行器：资源发现/版本解析/升序应用/版本表/物理 schema 对账修复/文件戳缓存。
/// 表名、元数据表、资源前缀与连接打开方式全部由宿主通过选项注入，不含业务表结构。
/// </summary>
public sealed class SqliteMigrationRunner
{
    private static readonly Regex VersionPattern = new(@"^(\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex IdentifierPattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
    private static readonly Regex CreateTablePattern = new(
        @"^\s*CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CreateIndexPattern = new(
        @"^\s*CREATE\s+(?:UNIQUE\s+)?INDEX\s+IF\s+NOT\s+EXISTS\s+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex AlterColumnPattern = new(
        @"^\s*ALTER\s+TABLE\s+([A-Za-z_][A-Za-z0-9_]*)\s+ADD\s+COLUMN\s+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly SqliteMigrationOptions _options;
    private readonly ConcurrentDictionary<string, string> _initializedFiles = new(StringComparer.OrdinalIgnoreCase);

    public SqliteMigrationRunner(SqliteMigrationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.ResourceAssembly);
        if (string.IsNullOrWhiteSpace(options.ResourcePrefix))
            throw new ArgumentException("ResourcePrefix cannot be empty.", nameof(options));
        ValidateIdentifier(options.MigrationsTable, nameof(options.MigrationsTable));
        ValidateIdentifier(options.VersionColumn, nameof(options.VersionColumn));
        ValidateIdentifier(options.AppliedAtColumn, nameof(options.AppliedAtColumn));
        ValidateIdentifier(options.NoteColumn, nameof(options.NoteColumn));
        if (!string.IsNullOrWhiteSpace(options.MetaTable))
        {
            ValidateIdentifier(options.MetaTable!, nameof(options.MetaTable));
            ValidateIdentifier(options.MetaKeyColumn, nameof(options.MetaKeyColumn));
            ValidateIdentifier(options.MetaValueColumn, nameof(options.MetaValueColumn));
        }
        _options = options;
        SchemaVersion = LatestMigrationVersion();
    }

    public int SchemaVersion { get; }

    public IReadOnlyList<SqliteMigrationResource> LoadMigrations()
    {
        var assembly = _options.ResourceAssembly;
        var migrations = new List<SqliteMigrationResource>();
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.StartsWith(_options.ResourcePrefix, StringComparison.Ordinal))
                continue;
            var name = resourceName.Substring(_options.ResourcePrefix.Length);
            var match = VersionPattern.Match(name);
            if (!match.Success)
                continue;
            var version = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"无法读取内嵌迁移资源：{resourceName}");
            using var reader = new StreamReader(stream);
            migrations.Add(new SqliteMigrationResource(version, name, reader.ReadToEnd()));
        }
        return migrations.OrderBy(m => m.Version).ToList();
    }

    public void EnsureSchema(SQLiteConnection connection)
    {
        var version = 0;
        if (SqliteSchemaProbe.TableExists(connection, _options.MigrationsTable))
        {
            var statement = SqliteSql.Select()
                .From(_options.MigrationsTable)
                .Select(SqliteSelectItem.Aggregate("MAX", _options.VersionColumn, "version"))
                .Build();
            version = SqliteStatementRunner.ScalarInt(connection, statement);
        }
        if (version < SchemaVersion)
            ApplyMigrations(connection);
        ValidateAndRepair(connection);
    }

    public void ApplyMigrations(SQLiteConnection connection)
    {
        SqliteDatabase.ExecuteNonQuery(connection, $@"
CREATE TABLE IF NOT EXISTS {_options.MigrationsTable} (
  {_options.VersionColumn} INTEGER PRIMARY KEY,
  {_options.AppliedAtColumn} TEXT NOT NULL,
  {_options.NoteColumn} TEXT
);");

        var applied = LoadAppliedVersions(connection);
        foreach (var migration in LoadMigrations())
        {
            if (applied.Contains(migration.Version))
                continue;

            var record = new SqliteInsertBuilder()
                .Into(_options.MigrationsTable)
                .OrIgnore()
                .Value(_options.VersionColumn, migration.Version)
                .Value(_options.AppliedAtColumn, PlatformClock.NowIso())
                .Value(_options.NoteColumn, migration.Name)
                .Build();
            SqliteDatabase.InImmediateTransaction(connection, () =>
            {
                SqliteDatabase.ExecuteNonQuery(connection, migration.Sql);
                SqliteStatementRunner.Execute(connection, record);
            });
        }
    }

    public IReadOnlyList<string> ExpectedTables()
        => EnumerateStatements()
            .Select(s => CreateTablePattern.Match(s))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public IReadOnlyList<string> ValidateAndRepair(SQLiteConnection connection)
    {
        var expectedTables = ExpectedTables();
        var existingTables = ReadNames(connection, "table");
        var repairs = new List<string>();
        var statements = EnumerateStatements();

        foreach (var statement in statements)
        {
            var match = CreateTablePattern.Match(statement);
            if (!match.Success) continue;
            var table = match.Groups[1].Value;
            if (existingTables.Contains(table)) continue;
            SqliteDatabase.ExecuteNonQuery(connection, statement);
            existingTables.Add(table);
            repairs.Add("table:" + table);
        }

        foreach (var statement in statements)
        {
            var match = AlterColumnPattern.Match(statement);
            if (!match.Success) continue;
            var table = match.Groups[1].Value;
            var column = match.Groups[2].Value;
            if (!existingTables.Contains(table) || ColumnExists(connection, table, column)) continue;
            SqliteDatabase.ExecuteNonQuery(connection, statement);
            repairs.Add("column:" + table + "." + column);
        }

        var existingIndexes = ReadNames(connection, "index");
        foreach (var statement in statements)
        {
            var match = CreateIndexPattern.Match(statement);
            if (!match.Success) continue;
            var index = match.Groups[1].Value;
            if (existingIndexes.Contains(index)) continue;
            SqliteDatabase.ExecuteNonQuery(connection, statement);
            existingIndexes.Add(index);
            repairs.Add("index:" + index);
        }

        var missingTables = expectedTables.Where(t => !existingTables.Contains(t)).ToList();
        if (missingTables.Count > 0)
        {
            throw new InvalidOperationException(
                $"{_options.IntegrityErrorPrefix}:missing-tables:" + string.Join(",", missingTables));
        }

        var missingColumns = statements
            .Select(s => AlterColumnPattern.Match(s))
            .Where(m => m.Success)
            .Select(m => (Table: m.Groups[1].Value, Column: m.Groups[2].Value))
            .Where(x => !existingTables.Contains(x.Table) || !ColumnExists(connection, x.Table, x.Column))
            .Select(x => x.Table + "." + x.Column)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (missingColumns.Count > 0)
        {
            throw new InvalidOperationException(
                $"{_options.IntegrityErrorPrefix}:missing-columns:" + string.Join(",", missingColumns));
        }

        if (repairs.Count > 0 && HasMeta)
        {
            var now = PlatformClock.NowIso();
            SetMeta(connection, _options.RepairedAtMetaKey, now);
            SetMeta(connection, _options.RepairsMetaKey, string.Join(",", repairs));
        }

        return repairs;
    }

    public void Initialize(string path, Action<SQLiteConnection>? afterEnsure = null)
    {
        var full = Path.GetFullPath(path);
        var stamp = ComputeFileStamp(full);
        if (!string.IsNullOrEmpty(stamp)
            && _initializedFiles.TryGetValue(full, out var cached)
            && string.Equals(cached, stamp, StringComparison.Ordinal))
            return;

        using var connection = Open(full, readOnly: false);
        EnsureSchema(connection);
        afterEnsure?.Invoke(connection);
        if (!string.IsNullOrEmpty(stamp)) _initializedFiles[full] = stamp;
        else _initializedFiles.TryRemove(full, out _);
    }

    public bool HasMeta => !string.IsNullOrWhiteSpace(_options.MetaTable);

    public void SetMetaIfChanged(SQLiteConnection connection, string key, string value)
    {
        EnsureMetaConfigured();
        try
        {
            var probe = SqliteSql.Select(_options.MetaTable!)
                .Select(_options.MetaValueColumn, "value")
                .Where(_options.MetaKeyColumn, SqliteCompare.Equal, key)
                .Build();
            var existing = SqliteStatementRunner.Scalar(connection, probe);
            if (string.Equals(Convert.ToString(existing, CultureInfo.InvariantCulture), value, StringComparison.Ordinal))
                return;
        }
        catch
        {
            // best-effort: meta table may not exist yet.
        }
        SetMeta(connection, key, value);
    }

    public void SetMeta(SQLiteConnection connection, string key, string value, bool onlyIfAbsent = false)
    {
        EnsureMetaConfigured();
        var builder = new SqliteInsertBuilder()
            .Into(_options.MetaTable!)
            .Value(_options.MetaKeyColumn, key)
            .Value(_options.MetaValueColumn, value);
        if (onlyIfAbsent) builder.OrIgnore(); else builder.OrReplace();
        SqliteStatementRunner.Execute(connection, builder.Build());
    }

    private SQLiteConnection Open(string path, bool readOnly)
        => _options.OpenConnection is not null
            ? _options.OpenConnection(path, readOnly)
            : SqliteDatabase.Open(path, readOnly);

    private void EnsureMetaConfigured()
    {
        if (!HasMeta)
            throw new InvalidOperationException("sqlite-migration-meta-table-not-configured");
    }

    private int LatestMigrationVersion()
    {
        var migrations = LoadMigrations();
        return migrations.Count == 0 ? 0 : migrations.Max(static m => m.Version);
    }

    private List<string> EnumerateStatements()
    {
        var result = new List<string>();
        foreach (var migration in LoadMigrations())
            result.AddRange(SplitSqlStatements(migration.Sql));
        return result;
    }

    private static IEnumerable<string> SplitSqlStatements(string sql)
    {
        var buffer = new StringBuilder();
        var inSingle = false;
        var inDouble = false;
        var inLineComment = false;
        var inBlockComment = false;

        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';

            if (inLineComment)
            {
                if (c == '\n') { inLineComment = false; buffer.Append('\n'); }
                continue;
            }
            if (inBlockComment)
            {
                if (c == '*' && next == '/') { inBlockComment = false; i++; }
                continue;
            }
            if (inSingle)
            {
                buffer.Append(c);
                if (c == '\'')
                {
                    if (next == '\'') { buffer.Append(next); i++; }
                    else inSingle = false;
                }
                continue;
            }
            if (inDouble)
            {
                buffer.Append(c);
                if (c == '"')
                {
                    if (next == '"') { buffer.Append(next); i++; }
                    else inDouble = false;
                }
                continue;
            }

            if (c == '-' && next == '-') { inLineComment = true; i++; continue; }
            if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }
            if (c == '\'') { inSingle = true; buffer.Append(c); continue; }
            if (c == '"') { inDouble = true; buffer.Append(c); continue; }
            if (c == ';')
            {
                var statement = buffer.ToString().Trim();
                buffer.Clear();
                if (statement.Length > 0) yield return statement;
                continue;
            }
            buffer.Append(c);
        }

        var tail = buffer.ToString().Trim();
        if (tail.Length > 0) yield return tail;
    }

    private static HashSet<string> ReadNames(SQLiteConnection connection, string type)
        => new(SqliteSchemaProbe.ListObjectNames(connection, type), StringComparer.Ordinal);

    private static bool ColumnExists(SQLiteConnection connection, string table, string column)
        => SqliteSchemaProbe.ColumnExists(connection, table, column);

    private HashSet<int> LoadAppliedVersions(SQLiteConnection connection)
    {
        var applied = new HashSet<int>();
        var statement = SqliteSql.Select()
            .From(_options.MigrationsTable)
            .Select(_options.VersionColumn, _options.VersionColumn)
            .Build();
        foreach (var version in SqliteStatementRunner.Query(connection, statement, row => row.Long(0)))
            applied.Add(Convert.ToInt32(version, CultureInfo.InvariantCulture));
        return applied;
    }

    private string ComputeFileStamp(string fullPath)
    {
        try
        {
            if (!File.Exists(fullPath)) return string.Empty;
            return FileStamp(fullPath) + "|" + FileStamp(fullPath + "-wal") + "|" + FileStamp(fullPath + "-shm");
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FileStamp(string path)
    {
        try
        {
            if (!File.Exists(path)) return "-";
            var info = new FileInfo(path);
            return $"{info.CreationTimeUtc.Ticks}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            return "-";
        }
    }

    private static void ValidateIdentifier(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || !IdentifierPattern.IsMatch(value))
            throw new ArgumentException("Invalid SQLite identifier: " + value, name);
    }
}
