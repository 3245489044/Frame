using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Operation.DataStoreDriven.Abstractions
{
    /// <summary>
    /// 三层层级引用管理端口（History→Task→Node 统一层级，LiteDB 引用管理的**唯一中立入口**）。
    /// 数据模型（P0 裁决 M:N，2026-11-21）：history 作为容器聚合多个 task；**同一 task 可归属多个 history**（M:N），
    /// task 以 M:N 关联多 node（同一节点可被多 task 共享引用）。
    /// <para>
    /// 模块化分离边界（用户确认语义 = 真多对多）：本端口只描述「层级实体之间存在哪种引用边」，
    /// 实现 = <see cref="HierarchyReferenceManager"/>（唯一中立端口实现）→ 三域接地服务 →
    /// <see cref="Graph.ReferenceGraphCoordinator"/>（唯一 LiteDB 写边 owner）。
    /// <para>写边守卫 <see cref="ReferenceGrounding"/> **不再实现本端口**（同一事实禁两条访问路径）。</para>
    /// 三层实例（<c>HierarchyMethod.Nodes/Tasks/History</c> 的 NodeRecord / 任务簿记 / ContainerRecord）**只依赖本接口**、
    /// 不触碰任何 LiteDB 具体类型，引用管理与实例承载据此正式切开。
    /// </para>
    /// <para>
    /// 边类型见 <see cref="CrossDbReferenceTypes"/>：<c>history_owns_task</c>（history→task，**M:N**：单父约束已按 C13 移除）、
    /// <c>cross_db_link</c>（task→node M:N）。历史节点集**派生** = 其全部任务的 task→node 边并集
    /// （历史节点集 = 其全部任务的节点并集，不独立存边）。
    /// </para>
    /// <para>
    /// 单值读禁止新增（禁 <c>GetHistoryOfTaskAsync</c>）：多归属下「task 的 history」不是事实，
    /// 只能由反向读口 + 有序投影派生（反向读口落地缺口见 03 附录 B.3；未实现前禁以单值读兜底）。
    /// </para>
    /// </summary>
    public interface IContainerMemberPort
    {
        // ---- history 根（单 history = 顶层 class 容器）----
        /// <summary>幂等建 history 根端点（<c>ResourceIdentifier.Id</c> = 裸历史身份）。</summary>
        Task EnsureContainerAsync(string historyId, CancellationToken ct = default);

        /// <summary>删除历史（级联清其 history_owns_task 出边）。返回是否命中删除。</summary>
        Task<bool> DeleteContainerAsync(string historyId, CancellationToken ct = default);

        // ---- history → task（M:N，幂等）----
        /// <summary>历史归拢任务（UMF：{Obsolete} 生产调用点归零；唯一写入口 = IMountPort(task_to_history)）。</summary>
        [Obsolete("UMF: 使用 IMountPort.ApplyAsync(MountIds.TaskToHistory)")]
        Task AttachMemberAsync(string historyId, string taskKey, CancellationToken ct = default);

        /// <summary>解除历史归拢（UMF：{Obsolete}）。</summary>
        [Obsolete("UMF: 使用 IMountPort.ApplyAsync(MountIds.TaskToHistory, Intent=Remove)")]
        Task DetachMemberAsync(string historyId, string taskKey, CancellationToken ct = default);

        /// <summary>
        /// 该历史归拢的任务键集（History class 容器成员）。
        /// <para>返回 <see cref="MemberKeySetResult"/>：空集必须携带声明面空因（如 <c>no-owned-task</c>），
        /// 禁以裸空列表吞掉空因。</para>
        /// </summary>
        Task<MemberKeySetResult> GetMemberKeysAsync(string historyId, CancellationToken ct = default);

        /// <summary>
        /// 批量版本（F3）：一次取多个历史的成员集（键 = historyId；缺失/空 ⇒ 空集 + 空因）。
        /// <para>缺省实现逐条回退（成本 = N+1）；生产实现必须覆写为单次图遍历（成本差异须在实现处声明）。</para>
        /// </summary>
        async Task<IReadOnlyDictionary<string, MemberKeySetResult>> GetMemberKeysManyAsync(
            IReadOnlyCollection<string> historyIds, CancellationToken ct = default)
        {
            var result = new Dictionary<string, MemberKeySetResult>(StringComparer.Ordinal);
            if (historyIds is null) return result;
            foreach (var id in historyIds)
            {
                if (string.IsNullOrWhiteSpace(id) || result.ContainsKey(id)) continue;
                result[id] = await GetMemberKeysAsync(id, ct).ConfigureAwait(false);
            }
            return result;
        }

        // ---- task ↔ node（M:N，一条 (task,workflowId,nodeKey) 一条 cross_db_link 边）----
        /// <summary>节点关联到任务（幂等加法；同一节点可被多任务共享引用）。</summary>
        [Obsolete("UMF: 使用 IMountPort.ApplyAsync(MountIds.NodeToTask)")]
        Task LinkMemberNodeAsync(string taskKey, string workflowId, string nodeKey, CancellationToken ct = default);

        /// <summary>解除节点与任务的关联（M:N 撤销边）。</summary>
        [Obsolete("UMF: 使用 IMountPort.ApplyAsync(MountIds.NodeToTask, Intent=Remove)")]
        Task UnlinkMemberNodeAsync(string taskKey, string workflowId, string nodeKey, CancellationToken ct = default);

        /// <summary>该 task 关联的节点键集（task 作用域寻址）。</summary>
        Task<IReadOnlyList<string>> GetMemberNodeKeysAsync(string taskKey, string workflowId, CancellationToken ct = default);

        /// <summary>
        /// 批量 task 节点键集（消 N+1：一次图枚举 + 按 task 分组）。
        /// <para>默认实现退化为逐条（兼容既有实现）；生产实现须覆盖为单次枚举。</para>
        /// </summary>
        async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetMemberNodeKeysManyAsync(
            IReadOnlyCollection<string> taskKeys, string workflowId, CancellationToken ct = default)
        {
            var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var taskKey in taskKeys)
            {
                result[taskKey] = await GetMemberNodeKeysAsync(taskKey, workflowId, ct).ConfigureAwait(false);
            }

            return result;
        }

        /// <summary>
        /// task 作用域候选节点投影（沿 cross_db_link 挂载 + NodeToNode 组合边 Kahn 拓扑，环内稳定序）。
        /// </summary>
        Task<IReadOnlyList<NodeProjectionItem>> ProjectMemberNodesAsync(string taskKey, string workflowId, CancellationToken ct = default);

        /// <summary>该历史的工作流节点键集（**派生**：= 其全部任务的节点并集，不独立存边；空集必带空因）。</summary>
        Task<MemberKeySetResult> GetContainerNodeKeysAsync(string historyId, string workflowId, CancellationToken ct = default);

        /// <summary>
        /// 反向读口（member → containers，M:N）：返回该 task 归属的全部 history 容器，**按归属边创建序号降序**。
        /// <para>序载体 = <see cref="ContainerMembership.CreatedSeq"/>（边盖章序号）；<c>0</c> = 未盖章，
        /// 原样透出并排在末尾，同时 <see cref="ContainerMembershipResult.OrderDecidable"/>=false +
        /// <c>unstamped-order</c> 诊断（禁伪造时序，禁静默退化键名序）。禁新增单值读
        /// <c>GetHistoryOfTaskAsync</c>：多归属下「task 的 history」不是事实，只能由本读口 + 有序投影派生。</para>
        /// </summary>
        Task<ContainerMembershipResult> GetContainerKeysAsync(string taskKey, CancellationToken ct = default);

        // ---- session（会话图子图：session.{name} 出边挂载的消息/产出节点；与 task 作用域正交）----
        /// <summary>会话子图节点键集（按 <c>session_owns</c> 出边返回会话挂载的业务节点键）。
        /// 入史层（L-B）读侧唯一入口：键形 <c>session.{name}.r{round}.msg.{seq}</c>
        /// （权威 = <see cref="SessionMessageKeys"/>；时序 = 键内 <c>(round, seq)</c>）。</summary>
        Task<IReadOnlyList<string>> GetSessionNodeKeysAsync(string sessionName, string workflowId, CancellationToken ct = default);

        /// <summary>会话子图投影（**时序序唯一实现**）：按 <see cref="SessionMessageKeys.OrderComparer"/>
        /// （round → seq → 键名）升序返回会话挂载节点投影项。
        /// 消费方（上下文构建/面板）一律用本方法取「有序会话节点」，禁各自 <c>OrderBy(ParseSeq)</c>。</summary>
        Task<IReadOnlyList<NodeProjectionItem>> ProjectSessionNodesAsync(string sessionName, string workflowId, CancellationToken ct = default);
    }
}
