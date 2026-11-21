using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Operation.DataStoreDriven.Abstractions;
using Operation.DataStoreDriven.Core;

namespace Operation.DataStoreDriven.Core;

/// <summary>
/// 三层层级引用管理端口实现（U8）：组合 history / task / session 三个域接地服务。
/// <para>三层实例只依赖 <see cref="IContainerMemberPort"/>，不触碰具体介质。</para>
/// </summary>
public sealed class HierarchyReferenceManager : IContainerMemberPort
{
    private readonly ContainerReferenceGrounding _history;
    private readonly TaskReferenceGrounding _tasks;
    private readonly SessionReferenceGrounding _sessions;

    public HierarchyReferenceManager(
        ContainerReferenceGrounding history,
        TaskReferenceGrounding tasks,
        SessionReferenceGrounding sessions)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _tasks = tasks ?? throw new ArgumentNullException(nameof(tasks));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    }

    public Task EnsureContainerAsync(string historyId, CancellationToken ct = default)
        => _history.EnsureHistoryMirrorAsync(historyId, ct);

    public Task<bool> DeleteContainerAsync(string historyId, CancellationToken ct = default)
        => _history.DeleteContainerAsync(historyId, ct);

    public Task AttachMemberAsync(string historyId, string taskKey, CancellationToken ct = default)
        => _history.AttachMemberAsync(historyId, taskKey, ct);

    public Task DetachMemberAsync(string historyId, string taskKey, CancellationToken ct = default)
        => _history.DetachMemberAsync(historyId, taskKey, ct);

    public Task<MemberKeySetResult> GetMemberKeysAsync(string historyId, CancellationToken ct = default)
        => _history.GetHistoryTasksAsync(historyId, ct);

    public Task<IReadOnlyDictionary<string, MemberKeySetResult>> GetMemberKeysManyAsync(
        IReadOnlyCollection<string> historyIds, CancellationToken ct = default)
        => _history.GetHistoryTasksManyAsync(historyIds, ct);

    public Task LinkMemberNodeAsync(string taskKey, string workflowId, string nodeKey, CancellationToken ct = default)
        => _tasks.EnsureTaskNodeLinkAsync(taskKey, workflowId, nodeKey, ct);

    public Task UnlinkMemberNodeAsync(string taskKey, string workflowId, string nodeKey, CancellationToken ct = default)
        => _tasks.UnlinkMemberNodeAsync(taskKey, workflowId, nodeKey, ct);

    public Task<IReadOnlyList<string>> GetMemberNodeKeysAsync(string taskKey, string workflowId, CancellationToken ct = default)
        => _tasks.GetMemberNodeKeysAsync(taskKey, workflowId, ct);

    public Task<IReadOnlyList<NodeProjectionItem>> ProjectMemberNodesAsync(string taskKey, string workflowId, CancellationToken ct = default)
        => _tasks.ProjectMemberNodesAsync(taskKey, workflowId, ct);

    public Task<MemberKeySetResult> GetContainerNodeKeysAsync(string historyId, string workflowId, CancellationToken ct = default)
        => _history.GetContainerNodeKeysAsync(historyId, workflowId, ct);

    public Task<ContainerMembershipResult> GetContainerKeysAsync(string taskKey, CancellationToken ct = default)
        => _history.GetTaskHistoriesAsync(taskKey, ct);

    public Task<IReadOnlyList<string>> GetSessionNodeKeysAsync(string sessionName, string workflowId, CancellationToken ct = default)
        => _sessions.GetSessionNodeKeysAsync(sessionName, workflowId, ct);

    public Task<IReadOnlyList<NodeProjectionItem>> ProjectSessionNodesAsync(string sessionName, string workflowId, CancellationToken ct = default)
        => _sessions.ProjectSessionNodesAsync(sessionName, workflowId, ct);

    // ---- history 域剩余操作（组合面唯一入口；ReferenceGrounding 不再持三域服务字段）----

    public Task EnsureHistoryMirrorAsync(string historyId, CancellationToken ct = default)
        => _history.EnsureHistoryMirrorAsync(historyId, ct);

    public Task RemoveHistoryMirrorAsync(string historyId, CancellationToken ct = default)
        => _history.RemoveHistoryMirrorAsync(historyId, ct);

    public Task<int> MergeHistoriesAsync(string intoHistory, string fromHistory, CancellationToken ct = default)
        => _history.MergeHistoriesAsync(intoHistory, fromHistory, ct);

    public Task<IReadOnlyDictionary<string, MemberKeySetResult>> GetHistoryWindowsManyAsync(
        IReadOnlyCollection<string> historyIds, CancellationToken ct)
        => _history.GetHistoryWindowsManyAsync(historyIds, ct);

    public Task<EndpointRekeyPlan> PlanEndpointRekeyAsync(IReadOnlyCollection<string> taskKeys, CancellationToken ct = default)
        => _history.PlanEndpointRekeyAsync(taskKeys, ct);

    public Task<EndpointRekeyResult> ApplyEndpointRekeyAsync(EndpointRekeyPlan plan, CancellationToken ct = default)
        => _history.ApplyEndpointRekeyAsync(plan, ct);

    // ---- task 域剩余操作 ----

    public Task EnsureTaskMirrorAsync(string taskKey, CancellationToken ct = default)
        => _tasks.EnsureTaskMirrorAsync(taskKey, ct);

    public Task RemoveTaskMirrorAsync(string taskKey, CancellationToken ct = default)
        => _tasks.RemoveTaskMirrorAsync(taskKey, ct);

    public Task ReconcileTaskAsync(string taskKey, IReadOnlyCollection<string> relatedNodeKeys,
        string workflowId = "", CancellationToken ct = default)
        => _tasks.ReconcileTaskAsync(taskKey, relatedNodeKeys, workflowId, ct);

    public Task<int> EnsureTaskNodeLinksAsync(
        string taskKey, string workflowId, IReadOnlyCollection<string> nodeKeys, CancellationToken ct = default)
        => _tasks.EnsureTaskNodeLinksAsync(taskKey, workflowId, nodeKeys, ct);

    public Task EnsureTaskNodeLinkAsync(string taskKey, string workflowId, string nodeKey, CancellationToken ct = default)
        => _tasks.EnsureTaskNodeLinkAsync(taskKey, workflowId, nodeKey, ct);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetMemberNodeKeysManyAsync(
        IReadOnlyCollection<string> taskKeys, string workflowId, CancellationToken ct = default)
        => _tasks.GetMemberNodeKeysManyAsync(taskKeys, workflowId, ct);

    public Task LinkSubTaskAsync(string parentTaskKey, string subTaskKey, CancellationToken ct = default)
        => _tasks.LinkSubTaskAsync(parentTaskKey, subTaskKey, ct);

    public Task UnlinkSubTaskAsync(string parentTaskKey, string subTaskKey, CancellationToken ct = default)
        => _tasks.UnlinkSubTaskAsync(parentTaskKey, subTaskKey, ct);

    public Task<IReadOnlyList<string>> GetSubTaskKeysAsync(string taskKey, CancellationToken ct = default)
        => _tasks.GetSubTaskKeysAsync(taskKey, ct);

    public Task<bool> LinkSubTaskCheckedAsync(string parentTaskKey, string subTaskKey, CancellationToken ct = default)
        => _tasks.LinkSubTaskCheckedAsync(parentTaskKey, subTaskKey, ct);

    // ---- session 域剩余操作 ----

    public Task EnsureSessionMirrorAsync(string sessionName, CancellationToken ct = default)
        => _sessions.EnsureSessionMirrorAsync(sessionName, ct);

    public Task RemoveSessionMirrorAsync(string sessionName, CancellationToken ct = default)
        => _sessions.RemoveSessionMirrorAsync(sessionName, ct);

    public Task AddSessionMessageLinkAsync(string sessionName, string workflowId, string nodeKey, CancellationToken ct = default)
        => _sessions.AddSessionMessageLinkAsync(sessionName, workflowId, nodeKey, ct);
}
