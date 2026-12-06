using System;
using System.Collections.Generic;
using DataCenter.Protocol.Views;

namespace DataCenter.DataView;

/// <summary>当前页表格投影结果：只从快照取行，不重新过滤或读取控件。</summary>
public sealed record TableProjectionModel(
    ViewQuery Query,
    IReadOnlyList<ViewRow> Rows,
    int? TotalCount,
    int Page,
    int PageCount);

public sealed class TableProjection : IViewProjection<TableProjectionModel>
{
    public TableProjectionModel Project(ViewSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new TableProjectionModel(snapshot.Query, snapshot.Page.Rows,
            snapshot.Page.TotalCount, snapshot.Page.Page, snapshot.Page.PageCount);
    }
}

/// <summary>分组与聚合投影结果：使用数据源给出的完整过滤结果统计。</summary>
public sealed record GroupSummaryModel(
    IReadOnlyList<ViewGroup> Groups,
    IReadOnlyDictionary<string, object?> Aggregates);

public sealed class GroupSummaryProjection : IViewProjection<GroupSummaryModel>
{
    public GroupSummaryModel Project(ViewSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new GroupSummaryModel(snapshot.Page.Groups, snapshot.Page.Aggregates);
    }
}

/// <summary>选择范围投影结果：Query 模式不伪装为已枚举 id 集。</summary>
public sealed record SelectionProjectionModel(
    ViewSelectionScope Scope,
    IReadOnlySet<string> Ids,
    IReadOnlySet<string> ExcludedIds,
    int? Count);

public sealed class SelectionProjection : IViewProjection<SelectionProjectionModel>
{
    public SelectionProjectionModel Project(ViewSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new SelectionProjectionModel(snapshot.Selection.Scope, snapshot.Selection.Ids,
            snapshot.Selection.ExcludedIds ?? new HashSet<string>(), snapshot.Selection.Count);
    }
}
