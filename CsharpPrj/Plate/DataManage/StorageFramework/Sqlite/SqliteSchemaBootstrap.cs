using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

public sealed record SqliteMetaEntry(string Key, string Value);

public sealed record SqliteMetaStoreSchema(
    string Table,
    string KeyColumn = "key",
    string ValueColumn = "value");

/// <summary>通用 SQLite 元数据键值存储：表名/列名由宿主声明，只负责参数化读写与幂等种子。</summary>
public sealed class SqliteMetaStore
{
    private readonly SqliteMetaStoreSchema _schema;

    public SqliteMetaStore(SqliteMetaStoreSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        _schema = schema;
        SqliteIdentifier.Require(schema.Table, nameof(schema.Table));
        SqliteIdentifier.Require(schema.KeyColumn, nameof(schema.KeyColumn));
        SqliteIdentifier.Require(schema.ValueColumn, nameof(schema.ValueColumn));
    }

    public SqliteMetaStoreSchema Schema => _schema;

    public string? Get(SQLiteConnection connection, string key, SQLiteTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(key);
        var statement = new SqliteSelectBuilder()
            .From(_schema.Table)
            .Select(_schema.ValueColumn)
            .WhereEquals(_schema.KeyColumn, key)
            .Limit(1)
            .Build();
        using var command = CreateCommand(connection, transaction, statement.Sql, statement.Parameters);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : SqliteValue.Text(value);
    }

    public IReadOnlyDictionary<string, string> GetAll(SQLiteConnection connection, SQLiteTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = new SqliteSelectBuilder()
            .From(_schema.Table)
            .Select(_schema.KeyColumn)
            .Select(_schema.ValueColumn)
            .Build();
        using var command = CreateCommand(connection, transaction, statement.Sql, statement.Parameters);
        using var reader = command.ExecuteReader();
        var map = SqliteDataReaderMap.FromReader(reader);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (map.IsNull(_schema.KeyColumn)) continue;
            result[map.Text(_schema.KeyColumn)] = map.Text(_schema.ValueColumn);
        }
        return result;
    }

    public void Set(
        SQLiteConnection connection,
        string key,
        string value,
        SQLiteTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        var statement = new SqliteInsertBuilder()
            .Into(_schema.Table)
            .Value(_schema.KeyColumn, key)
            .Value(_schema.ValueColumn, value)
            .OnConflictUpdate(new[] { _schema.KeyColumn }, new[] { _schema.ValueColumn })
            .Build();
        Execute(connection, transaction, statement);
    }

    public void Seed(
        SQLiteConnection connection,
        IEnumerable<SqliteMetaEntry> entries,
        SQLiteTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var entry in entries)
        {
            ArgumentNullException.ThrowIfNull(entry);
            var statement = new SqliteInsertBuilder()
                .Into(_schema.Table)
                .OrIgnore()
                .Value(_schema.KeyColumn, entry.Key)
                .Value(_schema.ValueColumn, entry.Value)
                .Build();
            Execute(connection, transaction, statement);
        }
    }

    internal static void ExecuteRaw(SQLiteConnection connection, SQLiteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal static int Execute(SQLiteConnection connection, SQLiteTransaction? transaction, SqliteStatement statement)
    {
        using var command = CreateCommand(connection, transaction, statement.Sql, statement.Parameters);
        return command.ExecuteNonQuery();
    }

    internal static SQLiteCommand CreateCommand(
        SQLiteConnection connection,
        SQLiteTransaction? transaction,
        string sql,
        IReadOnlyDictionary<string, object?>? parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.AddRange(parameters);
        return command;
    }
}

public sealed record SqliteSchemaBootstrapSpec(
    string SchemaSql,
    IReadOnlyList<string>? ExpectedTables = null,
    SqliteMetaStoreSchema? Meta = null,
    IReadOnlyList<SqliteMetaEntry>? MetaSeeds = null,
    bool VerifyColumns = false);

/// <summary>
/// 单包 DDL 的通用 SQLite Schema 引导：执行建表 SQL、幂等种子 meta、验证期望表存在；
/// 表/列与 meta 键均由宿主通过 spec 声明，框架不包含业务表名。
/// </summary>
public sealed class SqliteSchemaBootstrap
{
    private readonly string _schemaSql;
    private readonly IReadOnlyList<string> _expectedTables;
    private readonly SqliteMetaStore? _meta;
    private readonly IReadOnlyList<SqliteMetaEntry> _metaSeeds;
    private readonly SqliteSchemaCatalog? _catalog;
    private readonly bool _verifyColumns;

    public SqliteSchemaBootstrap(SqliteSchemaBootstrapSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (string.IsNullOrWhiteSpace(spec.SchemaSql))
            throw new ArgumentException("SchemaSql 不能为空", nameof(spec));
        _schemaSql = spec.SchemaSql;
        _catalog = SqliteSchemaCatalog.Parse(new[] { spec.SchemaSql });
        _expectedTables = spec.ExpectedTables?.Where(static t => !string.IsNullOrWhiteSpace(t))
                              .Select(static t => SqliteIdentifier.Require(t.Trim(), "ExpectedTables"))
                              .ToArray()
                          ?? _catalog.ExpectedTables();
        _meta = spec.Meta is null ? null : new SqliteMetaStore(spec.Meta);
        _metaSeeds = spec.MetaSeeds?.ToArray() ?? Array.Empty<SqliteMetaEntry>();
        _verifyColumns = spec.VerifyColumns;
    }

    public IReadOnlyList<string> ExpectedTables => _expectedTables;

    public SqliteMetaStore? Meta => _meta;

    /// <summary>按本包 DDL 派生表映射（列/主键/类型单源）；未知表显式失败。</summary>
    public SqliteTableMap CreateMap(
        string table,
        IEnumerable<string>? readColumns = null,
        IEnumerable<string>? keyColumns = null)
        => _catalog!.CreateMap(table, readColumns, keyColumns);

    public static SqliteSchemaBootstrap FromResource(
        Assembly assembly,
        string resourceName,
        SqliteMetaStoreSchema? meta = null,
        IReadOnlyList<SqliteMetaEntry>? metaSeeds = null,
        IReadOnlyList<string>? expectedTables = null,
        bool verifyColumns = false)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (string.IsNullOrWhiteSpace(resourceName))
            throw new ArgumentException("资源名不能为空", nameof(resourceName));
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"无法读取内嵌 Schema 资源：{resourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return new SqliteSchemaBootstrap(new SqliteSchemaBootstrapSpec(
            reader.ReadToEnd(),
            expectedTables,
            meta,
            metaSeeds,
            verifyColumns));
    }

    /// <summary>
    /// 幂等执行 schema：可选在期望表全部存在时跳过；否则执行 DDL、幂等种子 meta 并校验表存在。
    /// 返回 1 表示实际执行了 DDL，0 表示命中 skipWhenTablesExist。
    /// </summary>
    public int EnsureSchema(
        SQLiteConnection connection,
        SQLiteTransaction? transaction = null,
        bool skipWhenTablesExist = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (skipWhenTablesExist
            && _expectedTables.Count > 0
            && SqliteSchemaProbe.TablesExist(connection, transaction, _expectedTables.ToArray()))
        {
            return 0;
        }

        SqliteMetaStore.ExecuteRaw(connection, transaction, _schemaSql);
        if (_meta is not null && _metaSeeds.Count > 0)
            _meta.Seed(connection, _metaSeeds, transaction);

        var missing = _expectedTables
            .Where(table => !SqliteSchemaProbe.TableExists(connection, table, transaction))
            .ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException(
                $"Schema bootstrap 后仍缺少表：{string.Join(",", missing)}");
        return 1;
    }

    /// <summary>对账：缺表/缺列/类型不符（可选）；返回差异清单（空 = 一致）。</summary>
    public IReadOnlyList<string> Verify(SQLiteConnection connection, bool reportExtraColumns = true)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (_catalog is not null && _verifyColumns)
            return _catalog.Verify(connection, maps: null, reportExtraColumns: reportExtraColumns);
        var differences = new List<string>();
        foreach (var table in _expectedTables)
        {
            if (!SqliteSchemaProbe.TableExists(connection, table))
                differences.Add($"{table}: 表不存在");
        }
        return differences;
    }
}
