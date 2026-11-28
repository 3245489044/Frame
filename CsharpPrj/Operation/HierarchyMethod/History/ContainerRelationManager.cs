using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Modules.Node.Identity;
using Modules.Node.Relations;
using Operation.DataStoreDriven.Abstractions;
using UniversalWorkflowFramework.Core.Models;
using UniversalWorkflowFramework.StorageFramework.Abstractions;

namespace Operation.Container;

/// <summary>
/// 历史关系管理实现（唯一 owner）—— 只承载 **history 层关系**（历史容器与 history→task 归拢），
/// History = Task 更上层的 class 容器（一个历史归拢多个任务）。
/// <para>
/// 职责边界（SingleImplementation / TH-12）：本实现**只编排**，写边原语委托 <see cref="IReferenceMaintenance"/>
/// （唯一守卫 → 图协调器纯写边），读边经 <see cref="IResourceReferenceStore"/>；不复制任何写边逻辑。
/// <para>
/// 分层口径：task→node 归属（cross_db_link）不在本类（属节点执行层 canonical 写边：attribution.ushar / IReferenceMaintenance）；
/// 历史节点集为**派生读**（= 归拢任务的节点并集），不再直写 history→node 边。
/// </para>
/// 实体真源在 SQL（节点库 / 任务集合 / 会话历史容器），引用图（LiteDB graph-log.db）只存关系投影，
/// 成员集（归拢任务）由图边推导，可 graph.rebuild 幂等重建。
/// 装配可空：未装配守卫/图则返回空集 / 诊断，不阻断运行（对齐「未装配返回诊断」模式）。
/// </para>
/// </summary>
public sealed class ContainerRelationManager : IContainerRelationManager
{
    private readonly IReferenceMaintenance? _maintenance;
    private readonly IResourceReferenceStore? _graph;
    private readonly IContainerMemberPort? _members;

    /// <param name="maintenance">引用维护守卫（可空；未装配则编排 no-op）。</param>
    /// <param name="graph">引用图读侧（可空；仅未装配成员端口时作兼容反查）。</param>
    /// <param name="members">层级成员端口（生产唯一反查面；未装配时退化到 <paramref name="graph"/> 兼容读）。</param>
    public ContainerRelationManager(
        IReferenceMaintenance? maintenance,
        IResourceReferenceStore? graph = null,
        IContainerMemberPort? members = null)
    {
        _maintenance = maintenance;
        _graph = graph;
        _members = members;
    }

    /// <summary>幂等建历史根端点；未装配守卫返回仅含 Id 的空视图（不写图）。</summary>
    public async Task<ContainerRecord> CreateAsync(string historyId, string? name = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(historyId);
        if (_maintenance is not null)
            await _maintenance.EnsureHistoryMirrorAsync(historyId, ct).ConfigureAwait(false);
        return new ContainerRecord(historyId, name ?? historyId, await GetTaskKeysAsync(historyId, ct).ConfigureAwait(false));
    }

    /// <summary>删除历史（级联清其引用边；未装配守卫返回 false）。</summary>
    public async Task<bool> DeleteAsync(string historyId, CancellationToken ct = default)
    {
        if (_maintenance is null) return false;
        await _maintenance.RemoveHistoryMirrorAsync(historyId, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>历史归拢任务（history → task，history_owns_task 边；幂等）。</summary>
    public Task AttachTaskAsync(string historyId, string taskKey, CancellationToken ct = default)
        => _maintenance is null ? Task.CompletedTask : _maintenance.AttachMemberAsync(historyId, taskKey, ct);

    /// <summary>解除历史归拢任务边。</summary>
    public Task DetachTaskAsync(string historyId, string taskKey, CancellationToken ct = default)
        => _maintenance is null ? Task.CompletedTask : _maintenance.DetachMemberAsync(historyId, taskKey, ct);

    // task→node 归属（cross_db_link）已移出本端口（分层收口：属节点执行层 canonical 写边 IReferenceMaintenance；
    // 历史节点集经 GetNodeKeysAsync 派生读，不直写 node 边）。写路径唯一 owner = ReferenceGrounding（节点层）。

    /// <summary>会话归属边（session_owns）：把会话消息/产出节点挂到会话根（入史层挂载；幂等加法）。</summary>
    public Task AddSessionMessageLinkAsync(string sessionName, string workflowId, string nodeKey, CancellationToken ct = default)
        => _maintenance is null ? Task.CompletedTask : _maintenance.AddSessionMessageLinkAsync(sessionName, workflowId, nodeKey, ct);

    /// <summary>返回该历史归拢的任务键集（History class 容器成员）。</summary>
    public async Task<IReadOnlyList<string>> GetTaskKeysAsync(string historyId, CancellationToken ct = default)
    {
        if (_maintenance is null) return Array.Empty<string>();
        return (await _maintenance.GetHistoryTasksAsync(historyId, ct).ConfigureAwait(false)).Keys;
    }

    /// <summary>批量成员集（R-21）：一次委托引用守卫的批量读，消除逐 root 的 N+1。</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetTaskKeysManyAsync(
        IReadOnlyCollection<string> historyIds, CancellationToken ct = default)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (_maintenance is null) return result;

        var many = await _maintenance.GetHistoryTasksManyAsync(historyIds, ct).ConfigureAwait(false);
        foreach (var pair in many) result[pair.Key] = pair.Value.Keys;
        return result;
    }

    /// <summary>反向成员查询（M:N）：投影自 <see cref="GetHistoryMembershipsAsync"/>（空因/序的唯一出口）。</summary>
    public async Task<IReadOnlyList<string>> GetHistoryKeysAsync(string taskKey, CancellationToken ct = default)
    {
        var result = await GetHistoryMembershipsAsync(taskKey, ct).ConfigureAwait(false);
        return result.Members.Select(static m => m.ContainerId).ToList();
    }

    /// <summary>
    /// 反向成员查询富结果（唯一反查实现）：生产路径 = <see cref="IContainerMemberPort.GetContainerKeysAsync"/>
    /// （单源 = 图读面入边 + 身份归一 + 边时序）；未装配成员端口时退化到本类兼容读（测试/未接线宿主）。
    /// <para>空集必须带空因：<c>relations-unassembled</c> 属「不可判定」，调用方禁当作「无父历史」。</para>
    /// </summary>
    public async Task<ContainerMembershipResult> GetHistoryMembershipsAsync(string taskKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(taskKey)) return ContainerMembershipResult.Empty("empty-member-key");
        if (_members is not null)
            return await _members.GetContainerKeysAsync(taskKey, ct).ConfigureAwait(false);
        if (_graph is null) return ContainerMembershipResult.Empty("relations-unassembled");

        var taskId = new ResourceIdentifier { ResourceType = NodeResourceTypes.Task, Id = taskKey };
        var refs = await _graph.GetReferencesAsync(taskId, includeIncoming: true, ct).ConfigureAwait(false);
        var members = new List<ContainerMembership>();
        foreach (var r in refs)
        {
            if (!r.IsIncoming) continue;
            if (!string.Equals(r.RefType, CrossDbReferenceTypes.HistoryOwnsTask, StringComparison.Ordinal)) continue;
            if (!string.Equals(r.Source?.ResourceType, NodeResourceTypes.History, StringComparison.Ordinal)) continue;
            // Source.Id 是图键反解后的裸身份（ResourceType 已单独给出）：只归一，禁端点文法解析。
            var historyId = NodeEndpointIds.NormalizeHistoryId(r.Source!.Id);
            if (historyId.Length > 0) members.Add(new ContainerMembership(historyId, r.CreatedSeq));
        }

        return ContainerMembershipResult.Of(members
            .OrderByDescending(static m => m.CreatedSeq)
            .ThenBy(static m => m.ContainerId, StringComparer.Ordinal)
            .ToList(), "no-membership");
    }

    public async Task<IReadOnlyList<ContainerMemberLink>> GetTasksAsync(string historyId, CancellationToken ct = default)
    {
        var keys = await GetTaskKeysAsync(historyId, ct).ConfigureAwait(false);
        return keys.Select(k => new ContainerMemberLink(historyId, k)).ToList();
    }

    /// <summary>返回该历史挂载的业务节点键（历史作用域寻址；派生：= 该历史全部任务的节点并集）。</summary>
    public async Task<IReadOnlyList<string>> GetNodeKeysAsync(string historyId, string workflowId, CancellationToken ct = default)
    {
        if (_maintenance is null) return Array.Empty<string>();
        return (await _maintenance.GetContainerNodeKeysAsync(historyId, workflowId, ct).ConfigureAwait(false)).Keys;
    }
}
