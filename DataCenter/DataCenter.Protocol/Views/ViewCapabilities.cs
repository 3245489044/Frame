using System;
using System.Collections.Generic;
using System.Linq;

namespace DataCenter.Protocol.Views;

/// <summary>数据源能力；未声明的查询能力必须显式拒绝，不能静默忽略条件。</summary>
public sealed record ViewSourceCapabilities(
    IReadOnlySet<ViewFilterOperator> FilterOperators,
    bool FullTextSearch,
    bool FilterGroups,
    bool MultiSort,
    bool FieldProjection,
    bool Paging,
    bool Cursor,
    bool TotalCount,
    bool Grouping,
    bool Aggregation,
    bool EnumerateIds,
    bool Revision)
{
    public static readonly ViewSourceCapabilities Full = new(
        Enum.GetValues<ViewFilterOperator>().Where(op => op != ViewFilterOperator.Custom).ToHashSet(),
        true, true, true, true, true, true, true, true, true, true, true);

    public static readonly ViewSourceCapabilities ReadOnlyBasic = new(
        new HashSet<ViewFilterOperator>
        {
            ViewFilterOperator.Eq,
            ViewFilterOperator.Ne,
            ViewFilterOperator.Contains,
            ViewFilterOperator.IsNull,
            ViewFilterOperator.NotNull
        },
        false, false, false, false, true, false, false, false, false, false, false);

    public IReadOnlyList<string> FindUnsupported(ViewQuery query)
    {
        var unsupported = new List<string>();
        if (query.Search is not null && !FullTextSearch) unsupported.Add("search");
        if (query.Sorts is { Count: > 1 } && !MultiSort) unsupported.Add("multi-sort");
        if (query.Fields is { Count: > 0 } && !FieldProjection) unsupported.Add("fields");
        if (query.GroupBy is { Count: > 0 } && !Grouping) unsupported.Add("grouping");
        if (query.Aggregates is { Count: > 0 } && !Aggregation) unsupported.Add("aggregates");
        if (query.Cursor is not null && !Cursor) unsupported.Add("cursor");
        if (query.PageSize > 0 && !Paging && query.Cursor is null) unsupported.Add("paging");
        if (query.IncludeTotalCount && !TotalCount) unsupported.Add("total-count");
        if (query.Filters is not null) CollectUnsupportedFilters(query.Filters, unsupported);
        return unsupported;
    }

    private void CollectUnsupportedFilters(
        IEnumerable<ViewFilterNode> nodes,
        ICollection<string> unsupported)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case ViewFilter filter when !FilterOperators.Contains(filter.Operator):
                    unsupported.Add("filter:" + filter.Operator);
                    break;
                case ViewFilterGroup group:
                    if (!FilterGroups) unsupported.Add("filter-group");
                    CollectUnsupportedFilters(group.Children, unsupported);
                    break;
            }
        }
    }
}

public interface IViewSource
{
    ViewSourceCapabilities Capabilities { get; }
    Task<ViewPage> QueryAsync(ViewQuery query, CancellationToken ct = default);
}
