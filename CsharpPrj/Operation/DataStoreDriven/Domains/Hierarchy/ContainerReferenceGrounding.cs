using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Modules.Node.Identity;
using Modules.Node.Relations;
using Operation.DataStoreDriven.Abstractions;
using Operation.DataStoreDriven.Core;
using Operation.DataStoreDriven.Graph;
using UniversalWorkflowFramework.Relations;
using UniversalWorkflowFramework.Relations.Gather.Adapters;
using UniversalWorkflowFramework.StorageFramework.Abstractions;
using Share.Conversation.Aggregates;
using UniversalWorkflowFramework.Core.Models;

namespace Operation.DataStoreDriven.Core;

/// <summary>history 域接地服务（U8 域半）：历史根镜像 / 历史↔task / 派生节点集 / 合并 / 端点重键。</summary>
public sealed class ContainerReferenceGrounding
{
    private readonly GraphEdgeWriter _edges;
    private readonly GraphMirrorWriter _mirrors;
    private readonly ReferenceGraphCoordinator _graph;
    private readonly IRelationPorts _ports;
    private readonly ContainerRelationSurface _relations;

    public ContainerReferenceGrounding(
        GraphEdgeWriter edges, GraphMirrorWriter mirrors, ReferenceGraphCoordinator graph,
        TaskReferenceGrounding tasks, IRelationPorts ports)
    {
        _edges = edges ?? throw new ArgumentNullException(nameof(edges));
        _mirrors = mirrors ?? throw new ArgumentNullException(nameof(mirrors));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        // task 镜像只经聚拢点 provision 承担（R-02）；此处只校验装配非空，不再持有第二写路径。
        ArgumentNullException.ThrowIfNull(tasks);
        _ports = ports ?? throw new ArgumentNullException(nameof(ports));
        _relations = new ContainerRelationSurface(_ports);
    }

    /// <summary>历史 class 容器根端点：幂等建 <c>history</c> 端点镜像（Id = 裸身份，与关系内核写边同一键空间）。</summary>
    public Task EnsureHistoryMirrorAsync(string historyId, CancellationToken ct = default)
    {
        var identity = RequireHistoryIdentity(historyId);
        return _mirrors.EnsureResourceAsync(
            new ResourceIdentifier { ResourceType = NodeResourceTypes.History, Id = identity },
            identity, ct);
    }

    /// <summary>移除历史根端点镜像（级联清边）。</summary>
    public Task RemoveHistoryMirrorAsync(string historyId, CancellationToken ct = default)
        => _graph.DeleteEndpointDurablyAsync(
            new ResourceIdentifier { ResourceType = NodeResourceTypes.History, Id = RequireHistoryIdentity(historyId) },
            "history-removed", ct);

    /// <summary>删除历史（返回是否命中删除）。</summary>
    public async Task<bool> DeleteContainerAsync(string historyId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(historyId)) return false;
        try
        {
            await RemoveHistoryMirrorAsync(historyId, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    /// <summary>历史归拢任务：history → task（history_owns_task，幂等加法；禁自环）。</summary>
    /// <remarks>聚拢点装配后端点镜像由 <c>provision=</c> 委托承担；未装配时保留兼容镜像（零回归）。</remarks>
    public async Task AttachMemberAsync(string historyId, string taskKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(historyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(taskKey);
        if (NodeEndpointIds.SameHistory(historyId, taskKey))
            throw new ContainerSelfLoopException(historyId, taskKey);
        if (!_relations.UsesGather)
        {
            // 端点补齐只有一个原语（聚拢点 provision=）；未装配 ⇒ 显式失败，禁止自行镜像（R-02）。
            throw new InvalidOperationException(
                "gather-unassembled：history_owns_task 端点补齐需聚拢点装配（禁未装配时自行镜像）");
        }
        var result = await _relations.AttachTaskAsync(historyId, taskKey, ct).ConfigureAwait(false);
        RelationResultGuard.ThrowIfFailed(result);
    }

    /// <summary>解除历史归拢任务边。</summary>
    public async Task DetachMemberAsync(string historyId, string taskKey, CancellationToken ct = default)
    {
        var result = await _relations.DetachTaskAsync(historyId, taskKey, ct).ConfigureAwait(false);
        // 未命中 = 已不存在（幂等删除）
        RelationResultGuard.ThrowIfFailed(result, allowNotFound: true);
    }

    /// <summary>按 HistoryTasks 派生集返回归拢的任务键集（空集必带空因）。</summary>
    public async Task<MemberKeySetResult> GetHistoryTasksAsync(string historyId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(historyId)) return MemberKeySetResult.Empty("empty-container-key");
        var result = await _relations.DeriveHistoryTasksAsync(historyId, ct).ConfigureAwait(false);
        return ToMemberKeys(result);
    }

    /// <summary>批量成员集（单源 = [Derive] HistoryTasks；一次批量求值，禁 N+1 逐 id 循环）。</summary>
    public async Task<IReadOnlyDictionary<string, MemberKeySetResult>> GetHistoryTasksManyAsync(
        IReadOnlyCollection<string> historyIds, CancellationToken ct)
    {
        var result = new Dictionary<string, MemberKeySetResult>(StringComparer.Ordinal);
        if (historyIds is null) return result;

        var scopes = historyIds
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(static id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .Select(static id => new RelationScope(id))
            .ToList();

        if (scopes.Count == 0) return result;

        var derived = await _relations
            .DeriveManyAsync(RelationOperationIds.DeriveHistoryTasks, scopes, ct)
            .ConfigureAwait(false);

        foreach (var scope in scopes)
            result[scope.SourceKey] = derived.TryGetValue(scope.SourceKey, out var one)
                ? ToMemberKeys(one)
                : MemberKeySetResult.Empty("no-member");

        return result;
    }

    /// <summary>批量窗口集（单源 = [Derive] HistoryWindows；一次批量求值，禁 N+1；空集必带空因）。</summary>
    public async Task<IReadOnlyDictionary<string, MemberKeySetResult>> GetHistoryWindowsManyAsync(
        IReadOnlyCollection<string> historyIds, CancellationToken ct)
    {
        var result = new Dictionary<string, MemberKeySetResult>(StringComparer.Ordinal);
        if (historyIds is null) return result;

        var scopes = historyIds
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(static id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .Select(static id => new RelationScope(id))
            .ToList();

        if (scopes.Count == 0) return result;

        var derived = await _relations
            .DeriveManyAsync(RelationOperationIds.DeriveHistoryWindows, scopes, ct)
            .ConfigureAwait(false);

        foreach (var scope in scopes)
            result[scope.SourceKey] = derived.TryGetValue(scope.SourceKey, out var one)
                ? ToMemberKeys(one)
                : MemberKeySetResult.Empty("no-member");

        return result;
    }

    /// <summary>历史的工作流节点键集（派生视图：<c>[Derive] HistoryNodes</c>；空集必带空因）。</summary>
    public async Task<MemberKeySetResult> GetContainerNodeKeysAsync(string historyId, string workflowId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(historyId)) return MemberKeySetResult.Empty("empty-container-key");
        var result = await _relations
            .DeriveHistoryNodesAsync(historyId, workflowId, ct)
            .ConfigureAwait(false);
        return ToMemberKeys(result);
    }

    /// <summary>派生结果 → 成员键集（空因唯一出口；非空集不放原因）。</summary>
    private static MemberKeySetResult ToMemberKeys(RelationQueryResult result)
        => result.Keys.Count > 0
            ? MemberKeySetResult.Of(result.Keys)
            : new MemberKeySetResult(
                result.Keys,
                result.EmptyReasons.Count > 0 ? result.EmptyReasons : new[] { "no-member" });

    /// <summary>
    /// task → history 反向读口（M:N）：按归属边 <c>history_owns_task</c> 的**创建序号降序**返回容器。
    /// <para>序载体 = <see cref="ResourceReference.CreatedSeq"/>（边盖章序号）；键名序只作同序稳定项，
    /// 不承担时序语义。未盖章（0）原样透出并靠后，经 <see cref="ContainerMembershipResult.OrderDecidable"/>
    /// + <c>unstamped-order</c> 诊断显式可见（禁伪造，禁静默退化）。</para>
    /// <para>单源 = 图读面（<see cref="IResourceReferenceStore.GetReferencesAsync"/> 的入边），
    /// 不另写「扫全部 history 再过滤」的无界形态（CostClass=high）。</para>
    /// </summary>
    public async Task<ContainerMembershipResult> GetTaskHistoriesAsync(string taskKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(taskKey)) return ContainerMembershipResult.Empty("empty-member-key");

        var task = new ResourceIdentifier { ResourceType = NodeResourceTypes.Task, Id = taskKey };
        var references = await ((IResourceReferenceStore)_graph)
            .GetReferencesAsync(task, includeIncoming: true, ct)
            .ConfigureAwait(false);

        var members = new List<ContainerMembership>();
        foreach (var reference in references)
        {
            if (!reference.IsIncoming) continue;
            if (!string.Equals(reference.RefType, RelationEdgeNames.HistoryOwnsTask, StringComparison.Ordinal)) continue;
            if (!string.Equals(reference.Source?.ResourceType, NodeResourceTypes.History, StringComparison.Ordinal)) continue;
            // Source.Id 是图键反解后的**裸身份**（ResourceType 单独给出）：端点文法（history.{id}）
            // 只接受图键形态，对裸身份恒 false。此处只做身份归一，禁二次解析。
            var historyId = NodeEndpointIds.NormalizeHistoryId(reference.Source!.Id);
            if (historyId.Length == 0) continue;
            members.Add(new ContainerMembership(historyId, reference.CreatedSeq));
        }

        var ordered = members
            .OrderByDescending(static m => m.CreatedSeq)
            .ThenBy(static m => m.ContainerId, StringComparer.Ordinal)
            .ToList();

        return ContainerMembershipResult.Of(ordered, "no-membership");
    }

    /// <summary>历史容器合并（move 批量：先挂后撤，补偿事务由维护端口承担；未装配维护端口 ⇒ 逐条兼容）。</summary>
    public async Task<int> MergeHistoriesAsync(string intoHistory, string fromHistory, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(intoHistory) || string.IsNullOrWhiteSpace(fromHistory)) return 0;
        if (string.Equals(intoHistory, fromHistory, StringComparison.Ordinal)) return 0;

        var tasks = await GetHistoryTasksAsync(fromHistory, ct).ConfigureAwait(false);
        if (tasks.Keys.Count == 0) return 0;

        if (_ports.Maintenance is { } maintenance)
        {
            var merged = await maintenance.MergeAsync(
                new RelationMergeRequest(
                    RelationOperationIds.MountTaskHistory,
                    tasks.Keys,
                    FromSourceKey: fromHistory,
                    ToSourceKey: intoHistory),
                ct).ConfigureAwait(false);
            RelationResultGuard.ThrowIfFailed(merged);
            return merged.Written;
        }

        await EnsureHistoryMirrorAsync(intoHistory, ct).ConfigureAwait(false);
        var moved = 0;
        foreach (var taskKey in tasks.Keys)
        {
            if (string.IsNullOrWhiteSpace(taskKey)) continue;
            await AttachMemberAsync(intoHistory, taskKey, ct).ConfigureAwait(false);
            await DetachMemberAsync(fromHistory, taskKey, ct).ConfigureAwait(false);
            moved++;
        }
        return moved;
    }

    /// <summary>K3 端点重键计划（只读）。</summary>
    public async Task<EndpointRekeyPlan> PlanEndpointRekeyAsync(
        IReadOnlyCollection<string> taskKeys, CancellationToken ct = default)
    {
        var resources = await _graph.GetAllResourcesAsync(ct).ConfigureAwait(false);
        var ids = resources.Select(r => r.Identifier).Where(id => id is not null).ToList();
        if (ids.Count == 0) return EndpointRekeyPlan.Empty;
        var byKey = await _graph.GetReferencesManyAsync(ids, includeIncoming: false, ct).ConfigureAwait(false);
        var edges = byKey.Values.SelectMany(list => list).Where(e => !e.IsIncoming).ToList();
        return EndpointKeyRekey.Plan(edges, taskKeys ?? Array.Empty<string>());
    }

    /// <summary>K3 端点重键执行（幂等，归属边经内核 <c>Origin=Rebuild</c>）。</summary>
    public Task<EndpointRekeyResult> ApplyEndpointRekeyAsync(EndpointRekeyPlan plan, CancellationToken ct = default)
        => EndpointKeyRekey.ApplyAsync(_graph, plan, ct, _ports);

    /// <summary>历史身份单源（空身份即抛；图端点 Id = 裸身份，禁止 <c>history.</c> 前缀进 Id）。</summary>
    public static string RequireHistoryIdentity(string historyId)
    {
        var identity = NodeEndpointIds.NormalizeHistoryId(historyId);
        if (identity.Length == 0)
            throw new ArgumentException("历史身份为空（history: / history. 不是身份）。", nameof(historyId));
        return identity;
    }
}
