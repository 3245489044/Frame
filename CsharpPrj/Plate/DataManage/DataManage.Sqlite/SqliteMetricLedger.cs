using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>指标账本表结构声明：表名与列名由宿主提供，框架不内置任何业务列名。</summary>
public sealed record SqliteMetricLedgerSchema(
    string Table,
    string BucketColumn,
    string DimensionColumn,
    string MetricColumn,
    string ValueColumn,
    string UpdatedColumn,
    string DefaultDimension = "global");

public sealed record SqliteMetricValueRow(string Dimension, string MetricKey, double Value);

/// <summary>
/// 通用指标账本读写：按（桶、维度、指标）累计增量/覆盖值，并汇总时间窗口。
/// 仅使用 Frame 查询/写入构造器，不包含业务表或指标含义。
/// </summary>
public sealed class SqliteMetricLedger
{
    private readonly SqliteMetricLedgerSchema _schema;

    public SqliteMetricLedger(SqliteMetricLedgerSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        _schema = schema;
        SqliteIdentifier.Require(schema.Table, nameof(schema.Table));
        SqliteIdentifier.Require(schema.BucketColumn, nameof(schema.BucketColumn));
        SqliteIdentifier.Require(schema.DimensionColumn, nameof(schema.DimensionColumn));
        SqliteIdentifier.Require(schema.MetricColumn, nameof(schema.MetricColumn));
        SqliteIdentifier.Require(schema.ValueColumn, nameof(schema.ValueColumn));
        SqliteIdentifier.Require(schema.UpdatedColumn, nameof(schema.UpdatedColumn));
    }

    public SqliteMetricLedgerSchema Schema => _schema;

    public void RecordDelta(
        SQLiteConnection connection,
        string bucket,
        string? dimension,
        string metricKey,
        double delta,
        string updatedAt)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var keyDimension = NormalizeDimension(dimension);
        var update = new SqliteUpdateBuilder()
            .Update(_schema.Table)
            .Set(SqliteAssignment.Increment(_schema.ValueColumn, delta))
            .Set(SqliteAssignment.Value(_schema.UpdatedColumn, updatedAt))
            .WhereEquals(_schema.BucketColumn, bucket)
            .WhereEquals(_schema.DimensionColumn, keyDimension)
            .WhereEquals(_schema.MetricColumn, metricKey)
            .Build();
        if (SqliteStatementExecutor.Execute(connection, update) > 0) return;
        var insert = new SqliteInsertBuilder()
            .Into(_schema.Table)
            .Value(_schema.BucketColumn, bucket)
            .Value(_schema.DimensionColumn, keyDimension)
            .Value(_schema.MetricColumn, metricKey)
            .Value(_schema.ValueColumn, delta)
            .Value(_schema.UpdatedColumn, updatedAt)
            .Build();
        SqliteStatementExecutor.Execute(connection, insert);
    }

    public void RecordValue(
        SQLiteConnection connection,
        string bucket,
        string? dimension,
        string metricKey,
        double value,
        string updatedAt)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var keyDimension = NormalizeDimension(dimension);
        var update = new SqliteUpdateBuilder()
            .Update(_schema.Table)
            .Set(SqliteAssignment.Value(_schema.ValueColumn, value))
            .Set(SqliteAssignment.Value(_schema.UpdatedColumn, updatedAt))
            .WhereEquals(_schema.BucketColumn, bucket)
            .WhereEquals(_schema.DimensionColumn, keyDimension)
            .WhereEquals(_schema.MetricColumn, metricKey)
            .Build();
        if (SqliteStatementExecutor.Execute(connection, update) > 0) return;
        var insert = new SqliteInsertBuilder()
            .Into(_schema.Table)
            .Value(_schema.BucketColumn, bucket)
            .Value(_schema.DimensionColumn, keyDimension)
            .Value(_schema.MetricColumn, metricKey)
            .Value(_schema.ValueColumn, value)
            .Value(_schema.UpdatedColumn, updatedAt)
            .Build();
        SqliteStatementExecutor.Execute(connection, insert);
    }

    public IReadOnlyList<SqliteMetricValueRow> SumByKey(
        SQLiteConnection connection,
        string fromBucket,
        string toBucket)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var statement = new SqliteSelectBuilder()
            .From(_schema.Table)
            .Select(_schema.DimensionColumn, "dimension_key")
            .Select(_schema.MetricColumn, "metric_key")
            .Select(SqliteSelectItem.Sum(_schema.ValueColumn, "total"))
            .Where(SqliteWhere.Gte(_schema.BucketColumn, fromBucket))
            .Where(SqliteWhere.Lte(_schema.BucketColumn, toBucket))
            .GroupBy(_schema.DimensionColumn)
            .GroupBy(_schema.MetricColumn)
            .Build();
        return SqliteStatementExecutor.Query(connection, statement, row => new SqliteMetricValueRow(
            row.IsNull(0) ? _schema.DefaultDimension : row.Text(0),
            row.IsNull(1) ? string.Empty : row.Text(1),
            row.IsNull(2) ? 0d : row.Double(2)));
    }

    private string NormalizeDimension(string? dimension)
        => string.IsNullOrWhiteSpace(dimension) ? _schema.DefaultDimension : dimension!;
}
