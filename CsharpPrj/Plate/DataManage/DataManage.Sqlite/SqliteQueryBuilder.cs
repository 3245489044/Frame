using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

public enum SqliteCompare
{
    Equal,
    NotEqual,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    Like,
}

public abstract record SqlitePredicate;

public sealed record SqliteCondition(string Column, SqliteCompare Operator, object? Value = null) : SqlitePredicate;

public sealed record SqliteExpressionCondition(
    SqliteExpression Left,
    SqliteCompare Operator,
    object? Value = null,
    SqliteExpression? Right = null) : SqlitePredicate;

public sealed record SqliteInCondition(
    SqliteExpression Left,
    IReadOnlyList<object?> Values,
    bool Negated = false) : SqlitePredicate;

public sealed record SqliteLikeCondition(
    SqliteExpression Left,
    string Pattern,
    string? Escape = null) : SqlitePredicate;

public sealed record SqliteOrPredicate(IReadOnlyList<SqlitePredicate> Predicates) : SqlitePredicate;

public sealed record SqliteAndPredicate(IReadOnlyList<SqlitePredicate> Predicates) : SqlitePredicate;

public sealed record SqliteNotPredicate(SqlitePredicate Predicate) : SqlitePredicate;

public sealed record SqliteExistsPredicate(SqliteSelectBuilder Subquery, bool Negated = false) : SqlitePredicate;

public sealed record SqliteStatement(string Sql, IReadOnlyDictionary<string, object?> Parameters);

public sealed record SqliteOrder(
    string Column,
    bool Descending = false,
    bool IsExpression = false,
    SqliteExpression? Expression = null);

/// <summary>SQLite 表达式构造器：只允许从列、字面量与受支持函数组合，不接受原始 SQL 片段。</summary>
public sealed class SqliteExpression
{
    private SqliteExpression(string sql)
    {
        Sql = sql;
    }

    internal string Sql { get; }

    public static SqliteExpression Column(string column)
        => new(SqliteAtoms.Qualify(column));

    public static SqliteExpression Text(string value)
        => new(SqliteAtoms.TextLiteral(value));

    public static SqliteExpression Number(long value)
        => new(value.ToString(CultureInfo.InvariantCulture));

    public static SqliteExpression Null()
        => new("NULL");

    public static SqliteExpression Lower(SqliteExpression expression)
        => new($"LOWER({Check(expression)})");

    public static SqliteExpression Length(SqliteExpression expression)
        => new($"LENGTH({Check(expression)})");

    public static SqliteExpression CastBlob(SqliteExpression expression)
        => new($"CAST({Check(expression)} AS BLOB)");

    public static SqliteExpression Coalesce(SqliteExpression expression, SqliteExpression fallback)
        => new($"COALESCE({Check(expression)},{Check(fallback)})");

    public static SqliteExpression NullIf(SqliteExpression expression, SqliteExpression fallback)
        => new($"NULLIF({Check(expression)},{Check(fallback)})");

    public static SqliteExpression CaseWhen(
        SqliteExpression left,
        SqliteCompare op,
        SqliteExpression right,
        SqliteExpression then,
        SqliteExpression? otherwise = null)
        => new($"CASE WHEN {Check(left)} {SqliteSelectBuilder.OperatorText(op)} {Check(right)} "
               + $"THEN {Check(then)} ELSE {Check(otherwise ?? Null())} END");

    public static SqliteExpression Concat(params SqliteExpression[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0) throw new ArgumentException("Concat 至少需要一个表达式", nameof(parts));
        return new("(" + string.Join(" || ", parts.Select(Check)) + ")");
    }

    public static SqliteExpression Substr(SqliteExpression expression, int start)
        => new($"substr({Check(expression)},{start.ToString(CultureInfo.InvariantCulture)})");

    public static SqliteExpression Substr(SqliteExpression expression, int start, int length)
        => new($"substr({Check(expression)},{start.ToString(CultureInfo.InvariantCulture)},{length.ToString(CultureInfo.InvariantCulture)})");

    public static SqliteExpression AggregateCount()
        => new("COUNT(*)");

    public static SqliteExpression CountDistinct(string column)
        => new($"COUNT(DISTINCT {SqliteAtoms.Qualify(column)})");

    public static SqliteExpression Add(params SqliteExpression[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0) throw new ArgumentException("Add 至少需要一个表达式", nameof(parts));
        return new("(" + string.Join(" + ", parts.Select(Check)) + ")");
    }

    public static SqliteExpression RowNumber(
        IEnumerable<string> partitionBy,
        IEnumerable<string> orderByDescending)
    {
        ArgumentNullException.ThrowIfNull(partitionBy);
        ArgumentNullException.ThrowIfNull(orderByDescending);
        var partitions = partitionBy.Select(SqliteAtoms.Qualify).ToList();
        var orders = orderByDescending.Select(SqliteAtoms.Qualify).ToList();
        if (partitions.Count == 0) throw new ArgumentException("ROW_NUMBER 缺少 PARTITION BY 列", nameof(partitionBy));
        if (orders.Count == 0) throw new ArgumentException("ROW_NUMBER 缺少 ORDER BY 列", nameof(orderByDescending));
        return new SqliteExpression(
            $"ROW_NUMBER() OVER (PARTITION BY {string.Join(", ", partitions)} ORDER BY {string.Join(" DESC, ", orders)} DESC)");
    }

    private static string Check(SqliteExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return expression.Sql;
    }
}

public sealed class SqliteSelectItem
{
    private readonly Func<SqliteParameterBag, string>? _renderFactory;

    private SqliteSelectItem(string expression, Func<SqliteParameterBag, string>? renderFactory = null)
    {
        Expression = expression;
        _renderFactory = renderFactory;
    }

    public string Expression { get; }

    internal string Render(SqliteParameterBag bag)
        => _renderFactory is null ? Expression : _renderFactory(bag);

    public static SqliteSelectItem Column(string column, string? alias = null)
        => new(SqliteAtoms.Qualify(column) + Alias(alias));

    public static SqliteSelectItem LiteralNull(string? alias = null)
        => new("NULL" + Alias(alias));

    public static SqliteSelectItem Count(string? alias = null)
        => new("COUNT(*)" + Alias(alias));

    public static SqliteSelectItem CountWhere(SqlitePredicate predicate, string? alias = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return new(string.Empty, bag =>
            $"COALESCE(SUM(CASE WHEN {SqlitePredicates.Render(predicate, bag)} THEN 1 ELSE 0 END),0)" + Alias(alias));
    }

    public static SqliteSelectItem SumWhere(
        string column,
        SqlitePredicate predicate,
        string? alias = null,
        bool coalesceZero = true)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var qualified = SqliteAtoms.Qualify(column);
        return new(string.Empty, bag =>
        {
            var sql = $"SUM(CASE WHEN {SqlitePredicates.Render(predicate, bag)} THEN {qualified} ELSE 0 END)";
            if (coalesceZero) sql = $"COALESCE({sql},0)";
            return sql + Alias(alias);
        });
    }

    public static SqliteSelectItem CountDistinct(string column, string? alias = null)
        => new($"COUNT(DISTINCT {SqliteAtoms.Qualify(column)})" + Alias(alias));

    public static SqliteSelectItem Sum(string column, string? alias = null, bool coalesceZero = false)
        => Sum(SqliteExpression.Column(column), alias, coalesceZero);

    public static SqliteSelectItem Sum(SqliteExpression expression, string? alias = null, bool coalesceZero = false)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var sql = $"SUM({expression.Sql})";
        if (coalesceZero) sql = $"COALESCE({sql},0)";
        return new SqliteSelectItem(sql + Alias(alias));
    }

    public static SqliteSelectItem FromExpression(SqliteExpression expression, string? alias = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return new SqliteSelectItem(expression.Sql + Alias(alias));
    }

    public static SqliteSelectItem CoalesceText(string column, string fallback, string? alias = null)
        => new($"COALESCE({SqliteAtoms.Qualify(column)},{SqliteAtoms.TextLiteral(fallback)})" + Alias(alias));

    public static SqliteSelectItem Aggregate(string function, string column, string? alias = null)
    {
        var fn = SqliteAtoms.Identifier(function);
        return new SqliteSelectItem($"{fn.ToUpperInvariant()}({SqliteAtoms.Qualify(column)})" + Alias(alias));
    }

    public static SqliteSelectItem CoalesceTextAggregate(string function, string column, string fallback, string? alias = null)
        => new($"COALESCE({SqliteAtoms.Identifier(function).ToUpperInvariant()}({SqliteAtoms.Qualify(column)}),{SqliteAtoms.TextLiteral(fallback)})" + Alias(alias));

    internal static string BuildAlias(string? alias)
        => string.IsNullOrWhiteSpace(alias) ? string.Empty : " AS " + SqliteAtoms.Identifier(alias);

    private static string Alias(string? alias) => BuildAlias(alias);
}

public static class SqliteWhere
{
    public static SqliteCondition Eq(string column, object? value) => new(column, SqliteCompare.Equal, value);
    public static SqliteCondition NotEq(string column, object? value) => new(column, SqliteCompare.NotEqual, value);
    public static SqliteCondition Gt(string column, object? value) => new(column, SqliteCompare.GreaterThan, value);
    public static SqliteCondition Gte(string column, object? value) => new(column, SqliteCompare.GreaterThanOrEqual, value);
    public static SqliteCondition Lt(string column, object? value) => new(column, SqliteCompare.LessThan, value);
    public static SqliteCondition Lte(string column, object? value) => new(column, SqliteCompare.LessThanOrEqual, value);
    public static SqliteCondition Like(string column, object? value) => new(column, SqliteCompare.Like, value);

    public static SqliteExpressionCondition Expr(SqliteExpression left, SqliteCompare op, object? value)
        => new(left, op, value);

    public static SqliteExpressionCondition Compare(SqliteExpression left, SqliteCompare op, SqliteExpression right)
        => new(left, op, Right: right);

    public static SqliteInCondition In(SqliteExpression left, params object?[] values)
        => new(left, values);

    public static SqliteInCondition In(string column, params object?[] values)
        => new(SqliteExpression.Column(column), values);

    public static SqlitePredicate And(params SqlitePredicate[] predicates)
        => new SqliteAndPredicate(predicates);

    public static SqlitePredicate Or(params SqlitePredicate[] predicates)
        => new SqliteOrPredicate(predicates);

    public static SqliteLikeCondition LikeEscaped(string column, string pattern, string escape = "\\")
        => new(SqliteExpression.Column(column), pattern, escape);

    public static SqliteLikeCondition LikeEscaped(SqliteExpression left, string pattern, string escape = "\\")
        => new(left, pattern, escape);
}

/// <summary>SQLite SELECT 语句声明式构造器：表名/列名校验、条件参数化、JOIN/子查询/排序/分组/LIMIT 统一生成 SQL。</summary>
public sealed class SqliteSelectBuilder
{
    private readonly List<SqliteSelectItem> _items = new();
    private readonly List<SqlitePredicate> _predicates = new();
    private readonly List<SqlitePredicate> _having = new();
    private readonly List<string> _groups = new();
    private readonly List<SqliteOrder> _orders = new();
    private readonly List<SqliteJoin> _joins = new();
    private string? _table;
    private string? _tableAlias;
    private SqliteSelectBuilder? _subquery;
    private string? _subqueryAlias;
    private int? _limit;
    private int? _offset;

    public SqliteSelectBuilder From(string table)
        => From(table, null);

    public SqliteSelectBuilder From(string table, string? alias)
    {
        _table = SqliteAtoms.Identifier(table);
        _tableAlias = string.IsNullOrWhiteSpace(alias) ? null : SqliteAtoms.Identifier(alias);
        return this;
    }

    public SqliteSelectBuilder FromSubquery(SqliteSelectBuilder subquery, string alias)
    {
        _subquery = subquery ?? throw new ArgumentNullException(nameof(subquery));
        _subqueryAlias = SqliteAtoms.Identifier(alias);
        _table = null;
        _tableAlias = null;
        return this;
    }

    public SqliteSelectBuilder LeftJoin(
        string table,
        string? alias,
        SqliteExpression left,
        SqliteCompare op,
        SqliteExpression right)
    {
        _joins.Add(new SqliteJoin("LEFT JOIN", SqliteAtoms.Identifier(table),
            string.IsNullOrWhiteSpace(alias) ? null : SqliteAtoms.Identifier(alias),
            left ?? throw new ArgumentNullException(nameof(left)), op, right ?? throw new ArgumentNullException(nameof(right))));
        return this;
    }

    public SqliteSelectBuilder LeftJoin(string table, string? alias, string leftColumn, SqliteCompare op, string rightColumn)
        => LeftJoin(table, alias, SqliteExpression.Column(leftColumn), op, SqliteExpression.Column(rightColumn));

    public SqliteSelectBuilder LeftJoin(
        SqliteSelectBuilder subquery,
        string alias,
        SqliteExpression left,
        SqliteCompare op,
        SqliteExpression right)
    {
        ArgumentNullException.ThrowIfNull(subquery);
        if (string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("子查询 JOIN 必须提供别名", nameof(alias));
        _joins.Add(new SqliteJoin("LEFT JOIN", null, SqliteAtoms.Identifier(alias),
            left ?? throw new ArgumentNullException(nameof(left)), op,
            right ?? throw new ArgumentNullException(nameof(right)), subquery));
        return this;
    }

    public SqliteSelectBuilder InnerJoin(
        string table,
        string? alias,
        SqliteExpression left,
        SqliteCompare op,
        SqliteExpression right)
    {
        _joins.Add(new SqliteJoin("INNER JOIN", SqliteAtoms.Identifier(table),
            string.IsNullOrWhiteSpace(alias) ? null : SqliteAtoms.Identifier(alias),
            left ?? throw new ArgumentNullException(nameof(left)), op, right ?? throw new ArgumentNullException(nameof(right))));
        return this;
    }

    public SqliteSelectBuilder InnerJoin(string table, string? alias, string leftColumn, SqliteCompare op, string rightColumn)
        => InnerJoin(table, alias, SqliteExpression.Column(leftColumn), op, SqliteExpression.Column(rightColumn));

    public SqliteSelectBuilder InnerJoin(
        SqliteSelectBuilder subquery,
        string alias,
        SqliteExpression left,
        SqliteCompare op,
        SqliteExpression right)
    {
        ArgumentNullException.ThrowIfNull(subquery);
        if (string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("子查询 JOIN 必须提供别名", nameof(alias));
        _joins.Add(new SqliteJoin("INNER JOIN", null, SqliteAtoms.Identifier(alias),
            left ?? throw new ArgumentNullException(nameof(left)), op,
            right ?? throw new ArgumentNullException(nameof(right)), subquery));
        return this;
    }

    public SqliteSelectBuilder Select(params SqliteSelectItem[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items.AddRange(items);
        return this;
    }

    public SqliteSelectBuilder Select(string column, string? alias = null)
        => Select(SqliteSelectItem.Column(column, alias));

    public SqliteSelectBuilder Select(SqliteExpression expression, string? alias = null)
        => Select(SqliteSelectItem.FromExpression(expression, alias));

    public SqliteSelectBuilder SelectCount(string? alias = null)
        => Select(SqliteSelectItem.Count(alias));

    public SqliteSelectBuilder SelectCountWhere(SqlitePredicate predicate, string? alias = null)
        => Select(SqliteSelectItem.CountWhere(predicate, alias));

    public SqliteSelectBuilder SelectSumWhere(
        string column,
        SqlitePredicate predicate,
        string? alias = null,
        bool coalesceZero = true)
        => Select(SqliteSelectItem.SumWhere(column, predicate, alias, coalesceZero));

    public SqliteSelectBuilder SelectCountDistinct(string column, string? alias = null)
        => Select(SqliteSelectItem.CountDistinct(column, alias));

    public SqliteSelectBuilder Where(SqlitePredicate predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (predicate is SqliteCondition condition)
            SqliteAtoms.Qualify(condition.Column);
        _predicates.Add(predicate);
        return this;
    }

    public SqliteSelectBuilder Where(SqliteCondition condition)
        => Where((SqlitePredicate)condition);

    public SqliteSelectBuilder Where(string column, SqliteCompare op, object? value)
        => Where(new SqliteCondition(column, op, value));

    public SqliteSelectBuilder WhereEquals(string column, object? value)
        => Where(SqliteWhere.Eq(column, value));

    public SqliteSelectBuilder WhereExpression(SqliteExpression left, SqliteCompare op, object? value)
        => Where(new SqliteExpressionCondition(left, op, value));

    public SqliteSelectBuilder WhereAny(params SqlitePredicate[] predicates)
    {
        ArgumentNullException.ThrowIfNull(predicates);
        if (predicates.Length == 0) throw new ArgumentException("WhereAny 至少需要一个条件", nameof(predicates));
        foreach (var predicate in predicates)
        {
            if (predicate is SqliteCondition condition) SqliteAtoms.Qualify(condition.Column);
        }
        _predicates.Add(new SqliteOrPredicate(predicates));
        return this;
    }

    public SqliteSelectBuilder GroupBy(string column)
    {
        _groups.Add(SqliteAtoms.Qualify(column));
        return this;
    }

    public SqliteSelectBuilder GroupBy(SqliteSelectItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _groups.Add(item.Expression);
        return this;
    }

    public SqliteSelectBuilder GroupBy(SqliteExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        _groups.Add(expression.Sql);
        return this;
    }

    public SqliteSelectBuilder Having(SqlitePredicate predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        _having.Add(predicate);
        return this;
    }

    public SqliteSelectBuilder Having(SqliteExpression left, SqliteCompare op, object? value)
        => Having(new SqliteExpressionCondition(left, op, value));

    public SqliteSelectBuilder OrderBy(string column, bool descending = false)
    {
        _orders.Add(new SqliteOrder(column, descending));
        return this;
    }

    public SqliteSelectBuilder OrderBy(SqliteSelectItem item, bool descending = false)
    {
        ArgumentNullException.ThrowIfNull(item);
        _orders.Add(new SqliteOrder(item.Expression, descending, IsExpression: true));
        return this;
    }

    public SqliteSelectBuilder OrderBy(SqliteExpression expression, bool descending = false)
    {
        ArgumentNullException.ThrowIfNull(expression);
        _orders.Add(new SqliteOrder(expression.Sql, descending, IsExpression: true, Expression: expression));
        return this;
    }

    public SqliteSelectBuilder Limit(int limit)
    {
        if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        _limit = limit;
        return this;
    }

    public SqliteSelectBuilder Offset(int offset)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        _offset = offset;
        return this;
    }

    public SqliteStatement Build()
    {
        var bag = new SqliteParameterBag();
        var sql = BuildInternal(bag);
        return new SqliteStatement(sql, bag.ToDictionary());
    }

    internal string BuildInternal(SqliteParameterBag bag)
    {
        if (string.IsNullOrWhiteSpace(_table) && _subquery is null)
            throw new InvalidOperationException("SELECT 缺少 FROM 表");
        if (_items.Count == 0) throw new InvalidOperationException("SELECT 缺少列");

        var sql = new StringBuilder();
        sql.Append("SELECT ").Append(string.Join(", ", _items.Select(i => i.Render(bag))));
        sql.Append(" FROM ");
        if (_subquery is not null)
        {
            sql.Append("(").Append(_subquery.BuildInternal(bag)).Append(") AS ").Append(_subqueryAlias);
        }
        else
        {
            sql.Append(_table);
            if (_tableAlias is not null) sql.Append(" AS ").Append(_tableAlias);
        }

        foreach (var join in _joins)
        {
            sql.Append(' ').Append(join.Kind).Append(' ');
            if (join.Subquery is not null)
            {
                sql.Append('(').Append(join.Subquery.BuildInternal(bag)).Append(") AS ").Append(join.Alias);
            }
            else
            {
                sql.Append(join.Table);
                if (join.Alias is not null) sql.Append(" AS ").Append(join.Alias);
            }
            sql.Append(" ON ").Append(join.Left.Sql).Append(' ')
                .Append(SqliteSelectBuilder.OperatorText(join.Operator)).Append(' ')
                .Append(join.Right.Sql);
        }

        SqlitePredicates.AppendWhere(sql, _predicates, bag);

        if (_groups.Count > 0)
            sql.Append(" GROUP BY ").Append(string.Join(", ", _groups));

        if (_having.Count > 0)
            sql.Append(" HAVING ").Append(string.Join(" AND ", _having.Select(p => SqlitePredicates.Render(p, bag))));

        if (_orders.Count > 0)
        {
            sql.Append(" ORDER BY ").Append(string.Join(", ",
                _orders.Select(o => (o.Expression is not null
                        ? o.Expression.Sql
                        : o.IsExpression ? o.Column : SqliteAtoms.Qualify(o.Column)) +
                                     (o.Descending ? " DESC" : " ASC"))));
        }

        if (_limit.HasValue)
            sql.Append(" LIMIT ").Append(_limit.Value.ToString(CultureInfo.InvariantCulture));
        else if (_offset.HasValue)
            sql.Append(" LIMIT -1");
        if (_offset.HasValue)
            sql.Append(" OFFSET ").Append(_offset.Value.ToString(CultureInfo.InvariantCulture));

        return sql.ToString();
    }

    internal static string OperatorText(SqliteCompare op) => op switch
    {
        SqliteCompare.Equal => "=",
        SqliteCompare.NotEqual => "<>",
        SqliteCompare.GreaterThan => ">",
        SqliteCompare.GreaterThanOrEqual => ">=",
        SqliteCompare.LessThan => "<",
        SqliteCompare.LessThanOrEqual => "<=",
        SqliteCompare.Like => "LIKE",
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    private sealed record SqliteJoin(
        string Kind,
        string? Table,
        string? Alias,
        SqliteExpression Left,
        SqliteCompare Operator,
        SqliteExpression Right,
        SqliteSelectBuilder? Subquery = null);
}

public enum SqliteConflictStrategy
{
    Excluded,
    CoalesceWithExisting,
    MaxWithExisting,
    PositiveOrExisting,
}

public sealed record SqliteConflictUpdate(
    string Column,
    SqliteConflictStrategy Strategy = SqliteConflictStrategy.Excluded);

public sealed class SqliteInsertBuilder
{
    private readonly List<KeyValuePair<string, object?>> _values = new();
    private string? _table;
    private readonly List<string> _conflictColumns = new();
    private readonly List<SqliteConflictUpdate> _updateColumns = new();
    private string? _conflict;
    private bool _doNothing;

    public SqliteInsertBuilder Into(string table)
    {
        _table = SqliteAtoms.Identifier(table);
        return this;
    }

    public SqliteInsertBuilder OrIgnore()
    {
        _conflict = "OR IGNORE";
        return this;
    }

    public SqliteInsertBuilder OrReplace()
    {
        _conflict = "OR REPLACE";
        return this;
    }

    public SqliteInsertBuilder OnConflictDoNothing()
    {
        _doNothing = true;
        return this;
    }

    public SqliteInsertBuilder Value(string column, object? value)
    {
        SqliteAtoms.Identifier(column);
        _values.Add(new KeyValuePair<string, object?>(column, value));
        return this;
    }

    public SqliteInsertBuilder Values(IEnumerable<KeyValuePair<string, object?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var pair in values) Value(pair.Key, pair.Value);
        return this;
    }

    public SqliteInsertBuilder OnConflictUpdate(IEnumerable<string> conflictColumns, IEnumerable<string> updateColumns)
    {
        ArgumentNullException.ThrowIfNull(updateColumns);
        return OnConflictUpdate(conflictColumns, updateColumns.Select(c => new SqliteConflictUpdate(c)));
    }

    public SqliteInsertBuilder OnConflictUpdate(
        IEnumerable<string> conflictColumns,
        IEnumerable<SqliteConflictUpdate> updates)
    {
        ArgumentNullException.ThrowIfNull(conflictColumns);
        ArgumentNullException.ThrowIfNull(updates);
        _conflictColumns.Clear();
        _updateColumns.Clear();
        _conflictColumns.AddRange(conflictColumns.Select(SqliteAtoms.Identifier));
        _updateColumns.AddRange(updates.Select(u =>
        {
            ArgumentNullException.ThrowIfNull(u);
            return new SqliteConflictUpdate(SqliteAtoms.Identifier(u.Column), u.Strategy);
        }));
        return this;
    }

    public SqliteStatement Build()
    {
        if (string.IsNullOrWhiteSpace(_table)) throw new InvalidOperationException("INSERT 缺少表");
        if (_values.Count == 0) throw new InvalidOperationException("INSERT 缺少列值");

        var columns = _values.Select(v => SqliteAtoms.Identifier(v.Key)).ToList();
        var bag = new SqliteParameterBag();
        var values = new List<string>(_values.Count);
        for (var i = 0; i < _values.Count; i++)
            values.Add(bag.Add(_values[i].Value));

        var sql = new StringBuilder();
        sql.Append("INSERT");
        if (_conflict is not null) sql.Append(' ').Append(_conflict);
        sql.Append(" INTO ").Append(_table)
            .Append("(").Append(string.Join(", ", columns)).Append(") VALUES(")
            .Append(string.Join(", ", values)).Append(")");

        if (_conflictColumns.Count > 0)
        {
            if (_updateColumns.Count == 0)
                throw new InvalidOperationException("ON CONFLICT 缺少更新列");
            sql.Append(" ON CONFLICT(").Append(string.Join(", ", _conflictColumns)).Append(") DO UPDATE SET ");
            sql.Append(string.Join(", ", _updateColumns.Select(u => u.Strategy switch
            {
                SqliteConflictStrategy.CoalesceWithExisting => $"{u.Column}=COALESCE(excluded.{u.Column},{_table}.{u.Column})",
                SqliteConflictStrategy.MaxWithExisting => $"{u.Column}=MAX({_table}.{u.Column},excluded.{u.Column})",
                SqliteConflictStrategy.PositiveOrExisting => $"{u.Column}=CASE WHEN excluded.{u.Column}>0 THEN excluded.{u.Column} ELSE {_table}.{u.Column} END",
                _ => $"{u.Column}=excluded.{u.Column}",
            })));
        }
        else if (_doNothing)
        {
            sql.Append(" ON CONFLICT DO NOTHING");
        }

        return new SqliteStatement(sql.ToString(), bag.ToDictionary());
    }
}

public sealed class SqliteInsertSelectBuilder
{
    private string? _table;
    private readonly List<string> _columns = new();
    private SqliteSelectBuilder? _select;
    private string? _conflict;

    public SqliteInsertSelectBuilder Into(string table)
    {
        _table = SqliteAtoms.Identifier(table);
        return this;
    }

    public SqliteInsertSelectBuilder OrIgnore()
    {
        _conflict = "OR IGNORE";
        return this;
    }

    public SqliteInsertSelectBuilder Columns(params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        _columns.Clear();
        _columns.AddRange(columns.Select(SqliteAtoms.Identifier));
        return this;
    }

    public SqliteInsertSelectBuilder Select(SqliteSelectBuilder select)
    {
        _select = select ?? throw new ArgumentNullException(nameof(select));
        return this;
    }

    public SqliteStatement Build()
    {
        if (string.IsNullOrWhiteSpace(_table)) throw new InvalidOperationException("INSERT SELECT 缺少表");
        if (_columns.Count == 0) throw new InvalidOperationException("INSERT SELECT 缺少列");
        if (_select is null) throw new InvalidOperationException("INSERT SELECT 缺少查询");
        var bag = new SqliteParameterBag();
        var selectSql = _select.BuildInternal(bag);
        var sql = new StringBuilder();
        sql.Append("INSERT");
        if (_conflict is not null) sql.Append(' ').Append(_conflict);
        sql.Append(" INTO ").Append(_table).Append("(").Append(string.Join(", ", _columns)).Append(") ")
            .Append(selectSql);
        return new SqliteStatement(sql.ToString(), bag.ToDictionary());
    }
}

public sealed class SqliteAssignment
{
    private readonly Func<SqliteParameterBag, string> _render;

    private SqliteAssignment(string column, Func<SqliteParameterBag, string> render, bool _)
    {
        Column = column;
        _render = render;
    }

    public string Column { get; }

    internal void Append(StringBuilder sql, SqliteParameterBag bag)
    {
        sql.Append(_render(bag));
    }

    public static SqliteAssignment Value(string column, object? value)
    {
        var id = SqliteAtoms.Identifier(column);
        return new SqliteAssignment(id, bag => $"{id}={bag.Add(value)}", true);
    }

    public static SqliteAssignment Coalesce(string column, object? value)
    {
        var id = SqliteAtoms.Identifier(column);
        return new SqliteAssignment(id, bag => $"{id}=COALESCE({id},{bag.Add(value)})", true);
    }

    public static SqliteAssignment CoalesceValue(string column, object? value)
    {
        var id = SqliteAtoms.Identifier(column);
        return new SqliteAssignment(id, bag => $"{id}=COALESCE({bag.Add(value)},{id})", true);
    }

    public static SqliteAssignment CoalesceNonEmpty(string column, object? value)
    {
        var id = SqliteAtoms.Identifier(column);
        return new SqliteAssignment(id, bag => $"{id}=COALESCE(NULLIF({id},''),{bag.Add(value)})", true);
    }

    public static SqliteAssignment IncrementCoalesce(string column, object? value)
    {
        var id = SqliteAtoms.Identifier(column);
        return new SqliteAssignment(id, bag => $"{id}=COALESCE({id},0)+{bag.Add(value)}", true);
    }

    public static SqliteAssignment Increment(string column, object? value)
    {
        var id = SqliteAtoms.Identifier(column);
        return new SqliteAssignment(id, bag => $"{id}={id}+{bag.Add(value)}", true);
    }

    public static SqliteAssignment MaxCoalesceText(string column, object? value)
    {
        var id = SqliteAtoms.Identifier(column);
        return new SqliteAssignment(id, bag => $"{id}=MAX(COALESCE({id},''),{bag.Add(value)})", true);
    }
}

public sealed class SqliteUpdateBuilder
{
    private string? _table;
    private readonly List<SqliteAssignment> _assignments = new();
    private readonly List<SqlitePredicate> _predicates = new();
    private bool _orIgnore;

    public SqliteUpdateBuilder Update(string table)
    {
        _table = SqliteAtoms.Identifier(table);
        return this;
    }

    public SqliteUpdateBuilder OrIgnore()
    {
        _orIgnore = true;
        return this;
    }

    public SqliteUpdateBuilder Set(SqliteAssignment assignment)
    {
        _assignments.Add(assignment ?? throw new ArgumentNullException(nameof(assignment)));
        return this;
    }

    public SqliteUpdateBuilder Where(SqlitePredicate predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (predicate is SqliteCondition condition) SqliteAtoms.Qualify(condition.Column);
        _predicates.Add(predicate);
        return this;
    }

    public SqliteUpdateBuilder Where(string column, SqliteCompare op, object? value)
        => Where(new SqliteCondition(column, op, value));

    public SqliteUpdateBuilder WhereEquals(string column, object? value)
        => Where(SqliteWhere.Eq(column, value));

    public SqliteUpdateBuilder WhereAny(params SqlitePredicate[] predicates)
    {
        ArgumentNullException.ThrowIfNull(predicates);
        if (predicates.Length == 0) throw new ArgumentException("WhereAny 至少需要一个条件", nameof(predicates));
        foreach (var predicate in predicates)
        {
            if (predicate is SqliteCondition condition) SqliteAtoms.Qualify(condition.Column);
        }
        _predicates.Add(new SqliteOrPredicate(predicates));
        return this;
    }

    public SqliteStatement Build()
    {
        if (string.IsNullOrWhiteSpace(_table)) throw new InvalidOperationException("UPDATE 缺少表");
        if (_assignments.Count == 0) throw new InvalidOperationException("UPDATE 缺少 SET 赋值");
        var bag = new SqliteParameterBag();
        var sql = new StringBuilder();
        sql.Append("UPDATE");
        if (_orIgnore) sql.Append(" OR IGNORE");
        sql.Append(' ').Append(_table).Append(" SET ");
        for (var i = 0; i < _assignments.Count; i++)
        {
            if (i > 0) sql.Append(", ");
            _assignments[i].Append(sql, bag);
        }
        SqlitePredicates.AppendWhere(sql, _predicates, bag);
        return new SqliteStatement(sql.ToString(), bag.ToDictionary());
    }
}

public sealed class SqliteDeleteBuilder
{
    private string? _table;
    private readonly List<SqlitePredicate> _predicates = new();

    public SqliteDeleteBuilder From(string table)
    {
        _table = SqliteAtoms.Identifier(table);
        return this;
    }

    public SqliteDeleteBuilder Where(SqlitePredicate predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (predicate is SqliteCondition condition) SqliteAtoms.Qualify(condition.Column);
        _predicates.Add(predicate);
        return this;
    }

    public SqliteDeleteBuilder Where(SqliteCondition condition)
        => Where((SqlitePredicate)condition);

    public SqliteDeleteBuilder Where(string column, SqliteCompare op, object? value)
        => Where(new SqliteCondition(column, op, value));

    public SqliteDeleteBuilder WhereEquals(string column, object? value)
        => Where(SqliteWhere.Eq(column, value));

    public SqliteDeleteBuilder WhereAny(params SqlitePredicate[] predicates)
    {
        ArgumentNullException.ThrowIfNull(predicates);
        if (predicates.Length == 0) throw new ArgumentException("WhereAny 至少需要一个条件", nameof(predicates));
        foreach (var predicate in predicates)
        {
            if (predicate is SqliteCondition condition) SqliteAtoms.Qualify(condition.Column);
        }
        _predicates.Add(new SqliteOrPredicate(predicates));
        return this;
    }

    public SqliteStatement Build()
    {
        if (string.IsNullOrWhiteSpace(_table)) throw new InvalidOperationException("DELETE 缺少表");
        var bag = new SqliteParameterBag();
        var sql = new StringBuilder();
        sql.Append("DELETE FROM ").Append(_table);
        SqlitePredicates.AppendWhere(sql, _predicates, bag);
        return new SqliteStatement(sql.ToString(), bag.ToDictionary());
    }
}

internal sealed class SqliteParameterBag
{
    private readonly Dictionary<string, object?> _parameters = new(StringComparer.Ordinal);
    private int _next;

    public string Add(object? value)
    {
        var name = "@p" + _next.ToString(CultureInfo.InvariantCulture);
        _next++;
        _parameters[name] = value;
        return name;
    }

    public Dictionary<string, object?> ToDictionary() => _parameters;
}

internal static class SqlitePredicates
{
    public static void AppendWhere(StringBuilder sql, IReadOnlyList<SqlitePredicate> predicates, SqliteParameterBag bag)
    {
        if (predicates.Count == 0) return;
        var clauses = new List<string>(predicates.Count);
        foreach (var predicate in predicates)
            clauses.Add(Render(predicate, bag));
        sql.Append(" WHERE ").Append(string.Join(" AND ", clauses));
    }

    internal static string Render(SqlitePredicate predicate, SqliteParameterBag bag)
    {
        switch (predicate)
        {
            case SqliteCondition condition:
            {
                var column = SqliteAtoms.Qualify(condition.Column);
                if (condition.Operator == SqliteCompare.Equal && condition.Value is null)
                    return $"{column} IS NULL";
                if (condition.Operator == SqliteCompare.NotEqual && condition.Value is null)
                    return $"{column} IS NOT NULL";
                return $"{column} {SqliteSelectBuilder.OperatorText(condition.Operator)} {bag.Add(condition.Value)}";
            }
            case SqliteExpressionCondition condition:
            {
                var left = condition.Left.Sql;
                if (condition.Right is not null)
                    return $"{left} {SqliteSelectBuilder.OperatorText(condition.Operator)} {condition.Right.Sql}";
                if (condition.Operator == SqliteCompare.Equal && condition.Value is null)
                    return $"{left} IS NULL";
                if (condition.Operator == SqliteCompare.NotEqual && condition.Value is null)
                    return $"{left} IS NOT NULL";
                return $"{left} {SqliteSelectBuilder.OperatorText(condition.Operator)} {bag.Add(condition.Value)}";
            }
            case SqliteInCondition inCondition:
            {
                if (inCondition.Values.Count == 0)
                    return inCondition.Negated ? "1=1" : "1=0";
                var parameters = inCondition.Values.Select(bag.Add).ToList();
                return $"{inCondition.Left.Sql} {(inCondition.Negated ? "NOT IN" : "IN")} ({string.Join(", ", parameters)})";
            }
            case SqliteLikeCondition likeCondition:
            {
                var pattern = bag.Add(likeCondition.Pattern);
                if (string.IsNullOrEmpty(likeCondition.Escape))
                    return $"{likeCondition.Left.Sql} LIKE {pattern}";
                if (likeCondition.Escape.Length != 1)
                    throw new ArgumentException("LIKE ESCAPE 必须是单个字符");
                return $"{likeCondition.Left.Sql} LIKE {pattern} ESCAPE {SqliteAtoms.TextLiteral(likeCondition.Escape)}";
            }
            case SqliteOrPredicate orPredicate:
                return "(" + string.Join(" OR ", orPredicate.Predicates.Select(p => Render(p, bag))) + ")";
            case SqliteAndPredicate andPredicate:
                return "(" + string.Join(" AND ", andPredicate.Predicates.Select(p => Render(p, bag))) + ")";
            case SqliteNotPredicate notPredicate:
                return "NOT (" + Render(notPredicate.Predicate, bag) + ")";
            case SqliteExistsPredicate existsPredicate:
            {
                ArgumentNullException.ThrowIfNull(existsPredicate.Subquery);
                var subquery = existsPredicate.Subquery.BuildInternal(bag);
                return (existsPredicate.Negated ? "NOT EXISTS (" : "EXISTS (") + subquery + ")";
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(predicate));
        }
    }
}

internal static class SqliteAtoms
{
    public static string Identifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            throw new ArgumentException("SQL 标识符不能为空", nameof(identifier));
        var trimmed = identifier.Trim();
        foreach (var ch in trimmed)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '_'))
                throw new ArgumentException($"非法 SQL 标识符：{identifier}", nameof(identifier));
        }
        return trimmed;
    }

    public static string Qualify(string column)
    {
        var dot = column.IndexOf('.');
        if (dot < 0) return Identifier(column);
        var table = Identifier(column[..dot]);
        var name = Identifier(column[(dot + 1)..]);
        return table + "." + name;
    }

    public static string Literal(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("文本字面量不能为空", nameof(value));
        foreach (var ch in value)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.'))
                throw new ArgumentException($"非法文本字面量：{value}", nameof(value));
        }
        return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    public static string TextLiteral(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (value.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("文本字面量不能包含 NUL", nameof(value));
        return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }
}
