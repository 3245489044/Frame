using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Share.DataSlice;

/// <summary>投影输入：只读账本区间 + 聚合身份（不存在聚合 ⇒ <see cref="Scope"/>=null，不伪造）。</summary>
public sealed record WorkflowProjectionInput(
    ISliceReadStore Store,
    WorkflowAggregateId Aggregate,
    long FromExclusive,
    long ToInclusive,
    WorkflowStateScope? Scope = null);

/// <summary>投影行（只读事实；不携带「已写/已生效」语义）。</summary>
public sealed record WorkflowProjectionRow(string Table, string Key, string? Content);

/// <summary>投影结果三态：可判定 + 行集；不可判定必须显式给原因，禁空集冒充完整。</summary>
public sealed record WorkflowProjectionResult(
    string Name,
    int Version,
    bool Decidable,
    string? Reason,
    IReadOnlyList<WorkflowProjectionRow> Rows)
{
    public static WorkflowProjectionResult Undecidable(string name, int version, string reason)
        => new(name, version, false, reason, Array.Empty<WorkflowProjectionRow>());
}

/// <summary>
/// 工作流投影：纯读函数。
/// <para>纪律：实现不得写任何 store（投影不是第二状态根）；需要物化由宿主统一写缓存。</para>
/// </summary>
public interface IWorkflowProjection
{
    string Name { get; }

    int Version { get; }

    WorkflowProjectionResult Project(WorkflowProjectionInput input);
}

/// <summary>
/// 默认区间投影：把账本区间内的变更投影为只读行（含内容原文）。
/// <para>用于四视图的公共骨架；领域视图可在其上做字段映射，但不得绕过账本直读业务表。</para>
/// </summary>
public sealed class SliceRangeProjection : IWorkflowProjection
{
    private readonly string _table;

    public SliceRangeProjection(string name, int version = 1, string table = SliceWorkflowStatePort.EventTable)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("投影名不可为空。", nameof(name));
        if (string.IsNullOrWhiteSpace(table)) throw new ArgumentException("投影表不可为空。", nameof(table));
        Name = name;
        Version = version;
        _table = table;
    }

    public string Name { get; }

    public int Version { get; }

    public WorkflowProjectionResult Project(WorkflowProjectionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var diff = SliceQuery.Diff(input.Store, input.FromExclusive, input.ToInclusive);
        if (!diff.Decidable)
        {
            return WorkflowProjectionResult.Undecidable(
                Name, Version, diff.Reason ?? "slice-undecidable");
        }

        var rows = new List<WorkflowProjectionRow>();
        foreach (var change in input.Store.GetChanges(input.FromExclusive, input.ToInclusive))
        {
            if (!string.Equals(change.Table, _table, StringComparison.Ordinal)) continue;
            if (!string.Equals(change.Key, input.Aggregate.ToString(), StringComparison.Ordinal)) continue;

            var content = change.Next is { } hash
                ? input.Store.GetBlob(hash) is { } bytes ? Encoding.UTF8.GetString(bytes) : null
                : null;
            rows.Add(new WorkflowProjectionRow(change.Table, change.Key, content));
        }

        return new WorkflowProjectionResult(Name, Version, true, null, rows);
    }
}

/// <summary>
/// 投影宿主：唯一执行入口 + 唯一重名判据（同名两投影 ⇒ 抛，禁静默覆盖）。
/// <para>宿主只调用纯投影并返回结果；不写业务 store。</para>
/// </summary>
public sealed class WorkflowProjectionHost
{
    private readonly IReadOnlyList<IWorkflowProjection> _projections;

    public WorkflowProjectionHost(IEnumerable<IWorkflowProjection> projections)
    {
        ArgumentNullException.ThrowIfNull(projections);
        var list = projections.ToList();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var projection in list)
        {
            if (projection is null) throw new ArgumentException("投影集合不得含 null。", nameof(projections));
            if (!names.Add(projection.Name))
                throw new ArgumentException($"投影重复注册：'{projection.Name}'（每视图恰 1 个 projector）。", nameof(projections));
        }

        _projections = list;
    }

    public IReadOnlyList<IWorkflowProjection> Projections => _projections;

    public IReadOnlyList<WorkflowProjectionResult> ProjectAll(WorkflowProjectionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return _projections.Select(p => p.Project(input)).ToList();
    }
}
