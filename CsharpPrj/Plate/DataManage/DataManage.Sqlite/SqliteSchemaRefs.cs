using System;
using System.Collections.Generic;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>表引用：由宿主声明的表名包装，可隐式转换为表名字符串。</summary>
public sealed class SqliteTableRef : IEquatable<SqliteTableRef>
{
    public SqliteTableRef(string name)
    {
        Name = SqliteIdentifier.Require(name, nameof(name));
    }

    public string Name { get; }

    public SqliteColumnRef Column(string column, SqliteColumnDomain? domain = null)
    {
        var columnRef = new SqliteColumnRef(this, column);
        if (domain is not null)
        {
            if (!string.Equals(domain.ColumnName, columnRef.Name, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"列域 {domain.Name} 绑定列 {domain.ColumnName} 与引用列 {columnRef.Name} 不一致", nameof(domain));
            return new SqliteColumnRef(this, column, domain);
        }
        return columnRef;
    }

    public static implicit operator string(SqliteTableRef table) => table.Name;

    public bool Equals(SqliteTableRef? other)
        => other is not null && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is SqliteTableRef other && Equals(other);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Name);

    public override string ToString() => Name;
}

/// <summary>列引用：由宿主声明的列名包装，可隐式转换为列名字符串。</summary>
public sealed class SqliteColumnRef : IEquatable<SqliteColumnRef>
{
    public SqliteColumnRef(string column)
    {
        Name = SqliteIdentifier.Require(column, nameof(column));
    }

    public SqliteColumnRef(SqliteTableRef table, string column, SqliteColumnDomain? domain = null)
    {
        Table = table ?? throw new ArgumentNullException(nameof(table));
        Name = SqliteIdentifier.Require(column, nameof(column));
        Domain = domain;
    }

    public SqliteTableRef? Table { get; }

    public string Name { get; }

    public SqliteColumnDomain? Domain { get; }

    public static implicit operator string(SqliteColumnRef column) => column.Name;

    public bool Equals(SqliteColumnRef? other)
        => other is not null && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is SqliteColumnRef other && Equals(other);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Name);

    public override string ToString() => Name;
}

/// <summary>
/// 列值域声明：宿主声明列允许值，框架提供校验与参数化查询辅助；
/// 框架不内置任何业务值。
/// </summary>
public sealed class SqliteColumnDomain
{
    private readonly HashSet<string> _values;

    public SqliteColumnDomain(
        string name,
        string columnName,
        IEnumerable<string> allowedValues,
        bool caseSensitive = false)
    {
        Name = SqliteIdentifier.Require(name, nameof(name));
        ColumnName = SqliteIdentifier.Require(columnName, nameof(columnName));
        if (allowedValues is null) throw new ArgumentNullException(nameof(allowedValues));
        _values = new HashSet<string>(
            allowedValues.Where(static v => !string.IsNullOrWhiteSpace(v)).Select(static v => v.Trim()),
            caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        if (_values.Count == 0)
            throw new ArgumentException("列值域至少需要一个允许值", nameof(allowedValues));
        CaseSensitive = caseSensitive;
    }

    public string Name { get; }
    public string ColumnName { get; }
    public bool CaseSensitive { get; }
    public IReadOnlyList<string> Values => _values.OrderBy(static v => v, StringComparer.Ordinal).ToList();

    public bool Contains(string? value)
        => value is not null && _values.Contains(value.Trim());

    public string Require(string? value)
    {
        if (!Contains(value))
            throw new ArgumentException($"列 {ColumnName} 的值域 {Name} 不包含：{value ?? "<null>"}", nameof(value));
        return value!.Trim();
    }

    public IReadOnlyList<string> Validate(IEnumerable<string?> values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        var invalid = new List<string>();
        foreach (var value in values)
        {
            if (!Contains(value)) invalid.Add(value ?? "<null>");
        }
        return invalid;
    }
}
