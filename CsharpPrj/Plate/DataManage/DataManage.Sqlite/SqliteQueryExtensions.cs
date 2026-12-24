using System;
using System.Collections.Generic;
using System.Linq;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>查询构造便利扩展：批量选列与可选/集合过滤；不引入任何业务列语义。</summary>
public static class SqliteQueryExtensions
{
    public static SqliteSelectBuilder SelectColumns(this SqliteSelectBuilder builder, params string[] columns)
        => SelectColumns(builder, (IEnumerable<string>)columns);

    public static SqliteSelectBuilder SelectColumns(this SqliteSelectBuilder builder, IEnumerable<string> columns)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(columns);
        foreach (var column in columns) builder.Select(column);
        return builder;
    }

    public static SqliteSelectBuilder WhereEqualsIf(this SqliteSelectBuilder builder, string column, string? value)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!string.IsNullOrWhiteSpace(value)) builder.WhereEquals(column, value);
        return builder;
    }

    public static SqliteSelectBuilder WhereIn(this SqliteSelectBuilder builder, string column, IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(values);
        var array = values as object?[] ?? values.ToArray();
        if (array.Length == 0) array = new object?[] { null };
        builder.Where(SqliteWhere.In(SqliteExpression.Column(column), array));
        return builder;
    }
}
