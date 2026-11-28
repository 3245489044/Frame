using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Operation.DataStoreDriven.Abstractions;

namespace Operation.Container;

/// <summary>
/// 历史关系管理端口（History = Task 更上层的 class 容器，归拢多 task）—— 纯抽象，零实现依赖。
/// 分层口径：本端口**只承载 history 层关系**——历史创建/删除、历史归拢任务（history→task）、
/// 派生节点读（= 归拢任务的节点并集）、会话归属边、图查询。
/// <para>
/// task→node 归属（cross_db_link）属**节点执行层**（attribution.ushar / INodeAttributionFlow），
/// 不在本端口（禁 history 直连 node）；历史节点集为派生视图（任务 task→node 边并集）。
/// </para>
/// 实现（Agent.Reference）只编排，写边原语委托 <c>IReferenceMaintenance</c>/图协调器（SingleImplementation/TH-12）。
/// 装配可空：未装配时消费方跳过，不阻断运行（对齐「未装配返回诊断」模式）。
/// </summary>
public interface IContainerRelationManager
{
    /// <summary>幂等建历史根端点（history.{historyId}）。</summary>
    Task<ContainerRecord> CreateAsync(string historyId, string? name = null, CancellationToken ct = default);

    /// <summary>删除历史（级联清其引用边）。返回是否命中删除。</summary>
    Task<bool> DeleteAsync(string historyId, CancellationToken ct = default);

    /// <summary>历史归拢任务（history → task，history_owns_task 边；幂等）。</summary>
    [Obsolete("UMF: 使用 IMountPort.ApplyAsync(MountIds.TaskToHistory)")]
    Task AttachTaskAsync(string historyId, string taskKey, CancellationToken ct = default);

    /// <summary>解除历史归拢任务边。</summary>
    [Obsolete("UMF: 使用 IMountPort.ApplyAsync(MountIds.TaskToHistory, Intent=Remove)")]
    Task DetachTaskAsync(string historyId, string taskKey, CancellationToken ct = default);

    /// <summary>返回该历史归拢的任务键集（History class 容器成员）。</summary>
    Task<IReadOnlyList<string>> GetTaskKeysAsync(string historyId, CancellationToken ct = default);

    /// <summary>批量版本（缺省逐条回退；真实实现宜覆写为单次图遍历）。</summary>
    async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetTaskKeysManyAsync(
        IReadOnlyCollection<string> historyIds, CancellationToken ct = default)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (historyIds is null) return result;
        foreach (var id in historyIds)
        {
            if (string.IsNullOrWhiteSpace(id) || result.ContainsKey(id)) continue;
            result[id] = await GetTaskKeysAsync(id, ct).ConfigureAwait(false);
        }
        return result;
    }

    /// <summary>反向成员查询：该 task 被哪些历史根归拢（M:N 真源 = 图边；禁 ur_tasks.ContainerId）。</summary>
    Task<IReadOnlyList<string>> GetHistoryKeysAsync(string taskKey, CancellationToken ct = default);

    /// <summary>
    /// 反向成员查询**富结果**（唯一空因/序出口）：成员项 + 空因 + 序可判性。
    /// <para>生产实现必须覆写为单源反查；缺省实现只适配既有测试替身（键序、未盖章），
    /// 不得作为生产路径。空因 <c>relations-unassembled</c> ⇒ 调用方须判「不可判定」，禁当作无成员。</para>
    /// </summary>
    async Task<ContainerMembershipResult> GetHistoryMembershipsAsync(string taskKey, CancellationToken ct = default)
    {
        var keys = await GetHistoryKeysAsync(taskKey, ct).ConfigureAwait(false);
        return keys.Count == 0
            ? ContainerMembershipResult.Empty("no-membership")
            : ContainerMembershipResult.Of(keys.Select(static k => new ContainerMembership(k, 0)).ToList());
    }

    /// <summary>返回该历史归拢的任务链接记录。</summary>
    Task<IReadOnlyList<ContainerMemberLink>> GetTasksAsync(string historyId, CancellationToken ct = default);

    /// <summary>返回该历史挂载的业务节点键（历史作用域寻址）。**派生**：= 该历史全部任务的节点并集。</summary>
    Task<IReadOnlyList<string>> GetNodeKeysAsync(string historyId, string workflowId, CancellationToken ct = default);

    /// <summary>会话归属边（session_owns）：会话消息节点 → 会话根（入史层挂载；幂等加法）。</summary>
    [Obsolete("UMF: 使用 IMountPort.ApplyAsync(MountIds.MessageToSession)")]
    Task AddSessionMessageLinkAsync(string sessionName, string workflowId, string nodeKey, CancellationToken ct = default);
}
