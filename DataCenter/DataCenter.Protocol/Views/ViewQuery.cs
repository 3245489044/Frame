using System.Collections.Generic;

namespace DataCenter.Protocol.Views;

public enum ViewFilterOperator
{
    Contains,
    StartsWith,
    EndsWith,
    Eq,
    Ne,
    Gt,
    Gte,
    Lt,
    Lte,
    In,
    IsNull,
    NotNull,
    Custom
}

public enum ViewFilterLogic
{
    All,
    Any
}

/// <summary>过滤表达式节点；叶条件为 <see cref="ViewFilter"/>，组合条件为 <see cref="ViewFilterGroup"/>。</summary>
public abstract record ViewFilterNode;

public sealed record ViewFilter(
    string Field,
    ViewFilterOperator Operator,
    object? Value = null,
    IReadOnlyList<object?>? Values = null) : ViewFilterNode
{
    public static ViewFilter Eq(string field, object? value) => new(field, ViewFilterOperator.Eq, value);
    public static ViewFilter Ne(string field, object? value) => new(field, ViewFilterOperator.Ne, value);
    public static ViewFilter Contains(string field, string value) => new(field, ViewFilterOperator.Contains, value);
    public static ViewFilter Gt(string field, object? value) => new(field, ViewFilterOperator.Gt, value);
    public static ViewFilter Gte(string field, object? value) => new(field, ViewFilterOperator.Gte, value);
    public static ViewFilter Lt(string field, object? value) => new(field, ViewFilterOperator.Lt, value);
    public static ViewFilter Lte(string field, object? value) => new(field, ViewFilterOperator.Lte, value);
    public static ViewFilter In(string field, IReadOnlyList<object?> values)
        => new(field, ViewFilterOperator.In, null, values);
    public static ViewFilter IsNull(string field) => new(field, ViewFilterOperator.IsNull);
    public static ViewFilter NotNull(string field) => new(field, ViewFilterOperator.NotNull);
}

public sealed record ViewFilterGroup(
    ViewFilterLogic Logic,
    IReadOnlyList<ViewFilterNode> Children) : ViewFilterNode
{
    public static ViewFilterGroup All(params ViewFilterNode[] children)
        => new(ViewFilterLogic.All, children);

    public static ViewFilterGroup Any(params ViewFilterNode[] children)
        => new(ViewFilterLogic.Any, children);
}

public sealed record ViewSort(string Field, bool Descending = false)
{
    public static ViewSort Asc(string field) => new(field, false);
    public static ViewSort Desc(string field) => new(field, true);
}

public sealed record ViewAggregate(string Operation, string? Field, string Alias)
{
    public static ViewAggregate Count(string alias = "count") => new("count", null, alias);
    public static ViewAggregate Sum(string field, string? alias = null)
        => new("sum", field, alias ?? field + "_sum");
    public static ViewAggregate Avg(string field, string? alias = null)
        => new("avg", field, alias ?? field + "_avg");
    public static ViewAggregate Min(string field, string? alias = null)
        => new("min", field, alias ?? field + "_min");
    public static ViewAggregate Max(string field, string? alias = null)
        => new("max", field, alias ?? field + "_max");
}

/// <summary>
/// 中立视图查询。DataSet 可以是表、状态域、节点类型、图查询名或任意数据源名称；
/// 根级 Filters 之间为 AND，OR 由 <see cref="ViewFilterGroup"/> 表达。
/// </summary>
public sealed record ViewQuery(
    string DataSet,
    string? Search = null,
    IReadOnlyList<ViewFilterNode>? Filters = null,
    IReadOnlyList<ViewSort>? Sorts = null,
    int Page = 0,
    int PageSize = 100,
    string? Cursor = null,
    IReadOnlyList<string>? Fields = null,
    IReadOnlyList<string>? GroupBy = null,
    IReadOnlyList<ViewAggregate>? Aggregates = null,
    bool IncludeTotalCount = true,
    string? ParentId = null);
