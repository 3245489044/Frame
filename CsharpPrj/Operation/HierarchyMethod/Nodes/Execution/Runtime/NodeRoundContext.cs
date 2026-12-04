using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using BasicMethod.Initialization.Errors;
using Modules.Node.Identity;
using Operation.HierarchyMethod.Nodes;
using Operation.HierarchyMethod.Nodes.Workflows;
using Share.HierarchySupport;
using Share.TaskStatusPool.Loops;

namespace Operation.HierarchyMethod.Nodes.Execution;

/// <summary>
/// 节点入参快照（中立形态）：入参字典 + 溯源（参数键 ← 上游节点输出端口，供图 NodeToNode 组合边持久化）。
/// 自 Agent 侧 NodeInputResolution 平移，去 Agent 类型依赖。
/// </summary>
public sealed record NodeInputSnapshot(
    IReadOnlyDictionary<string, object?> Parameters,
    IReadOnlyDictionary<string, (string Node, string Port)> Provenance);

/// <summary>
/// 一轮节点编排的共享上下文（自 Agent RoundPipelineContext 平移，中立化）：
/// 承载编排数据空间（Vars，<see cref="IDataSpace"/>）、会话/取消/错误归集，以及步骤产物暂存与持久化登记。
/// 不含 Agent 专属状态适配器（StateContextAdapter）——状态外置由 Agent 适配器在装配期注入 Vars 来源
/// （如 StateCenter.Transient 层视图或进程内内存 DataSpace）。
/// </summary>
public sealed class NodeRoundContext
{
    public NodeRoundContext(IDataSpace vars)
    {
        Vars = vars;
    }

    /// <summary>编排数据空间（步骤间共享；来源由装配期注入，如 StateCenter.Transient 层视图或内存 DataSpace）。</summary>
    public IDataSpace Vars { get; }

    /// <summary>本轮取消令牌（每次运行经编排器注入）。</summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>本轮会话作用域（taskKey，供 task→node 归属边与读侧 task 过滤）。由编排器注入。</summary>
    public string? SessionId { get; set; }

    /// <summary>
    /// 运行 id（单 trace 关联键）：由宿主注入；缺省由执行壳按 <see cref="SessionId"/> + <see cref="RoundNo"/>
    /// 派生稳定键（session#R&lt;n&gt;），不伪造空串。
    /// </summary>
    public string? ExecutionId { get; set; }

    /// <summary>本轮所属并发组（L2）；null = 未成组。节点租约用于审计/组内可见化。</summary>
    public string? GroupKey { get; set; }

    /// <summary>本轮轮序号（1-based；= 轮级关联键 <c>会话键#R&lt;n&gt;</c> 的 n，标识单源见 Agent 侧 <c>FactIds.Round</c>／<c>AgentInstance.RoundKey</c>；旧形态 <c>runId+"R"+n</c> 已废除）。
    /// 本层只当不透明整数承载，不感知类型；0 = 未注入（直跑/非 Agent 路径，埋点方据此跳过观测）。</summary>
    public int RoundNo { get; set; }

    /// <summary>
    /// 执行契约选项（F5）：编排器在步骤边界据此判 E1（步次闭合），执行器据此判 E2/E3 严格度。
    /// null = 默认 <see cref="RoundContractOptions.Default"/>（Report，零回归）。
    /// </summary>
    public RoundContractOptions? ContractOptions { get; set; }

    /// <summary>
    /// 透明 run 作用域槽（跨层中性透传）：由宿主（Agent 运行持有方）每轮填充当前 run 作用域对象，
    /// 供本节点编排期间到达深层函数/过滤器的显式承载——AsyncLocal 去除后的替代通道。
    /// 本层（Operation.HierarchyMethod，CsharpPrj）只当不透明 object 承载，不感知类型、不触发反依赖；
    /// 无宿主填充 = null（直跑 / 非 Agent 路径零影响，维持既有 no-op 语义）。
    /// </summary>
    public object? RunScopeSlot { get; set; }

    /// <summary>本轮非取消错误信息（步骤执行异常归集，无异常为 null）。</summary>
    public string? Error { get; set; }

    /// <summary>本轮错误分类（强类型归因；无异常为 null）。</summary>
    public ErrorClass? ErrorClass { get; set; }

    /// <summary>首个出错步骤名（错误归因；无异常为 null）。</summary>
    public string? ErrorStep { get; set; }

    /// <summary>失败一等表示（单源；与 <see cref="Error"/> 并存一迭代）。</summary>
    public RoundFailure? Failure { get; set; }

    /// <summary>强类型失败步骤（与 <see cref="Failure"/> 同源；无强类型失败为 null）。</summary>
    public string? FailedStep { get; set; }

    // ---- 节点租约暂存（步骤执行者登记；onAfterStep 持久化成功后发布 Completed）----
    private readonly Dictionary<string, (NodeLeaseKey Key, string TaskKey, IReadOnlyDictionary<string, object?> Ports)> _stepLeases =
        new(StringComparer.Ordinal);

    /// <summary>登记某步骤的租约发布信息（执行者调用；持久化成功后由 onAfterStep 发布）。</summary>
    public void RecordLease(string stepName, NodeLeaseKey key, string taskKey, IReadOnlyDictionary<string, object?> ports)
        => _stepLeases[stepName] = (key, taskKey, ports);

    /// <summary>取某步骤的租约发布信息；未登记返回 false。</summary>
    public bool TryGetLease(string stepName, out NodeLeaseKey key, out string taskKey, out IReadOnlyDictionary<string, object?> ports)
    {
        if (_stepLeases.TryGetValue(stepName, out var lease))
        {
            key = lease.Key;
            taskKey = lease.TaskKey;
            ports = lease.Ports;
            return true;
        }
        key = default;
        taskKey = string.Empty;
        ports = new Dictionary<string, object?>();
        return false;
    }

    // ---- 步骤契约违规（执行器统一收集；轮末一次性报告，禁各函数自定错误码） ----
    private readonly List<ContractViolation> _contractViolations = new();

    /// <summary>本轮累计的契约违规（结构事实；轮末一次性报告）。</summary>
    public IReadOnlyList<ContractViolation> ContractViolations => _contractViolations;

    /// <summary>登记一次契约违规（执行器调用；同键重复登记不合并，保留全部证据）。</summary>
    public void ReportContractViolation(ContractViolation violation)
    {
        ArgumentNullException.ThrowIfNull(violation);
        _contractViolations.Add(violation);
    }

    // ---- 步骤归一决策（decisionAdapter 产物；域词表 → stop/continue/error） ----
    private readonly Dictionary<string, StepDecision> _stepDecisions = new(StringComparer.Ordinal);

    /// <summary>登记某步骤的归一决策（执行器调用）。</summary>
    public void SetStepDecision(string stepName, StepDecision decision)
        => _stepDecisions[stepName] = decision;

    /// <summary>取某步骤的归一决策；未登记返回 false。</summary>
    public bool TryGetStepDecision(string stepName, out StepDecision decision)
        => _stepDecisions.TryGetValue(stepName, out decision);

    // ---- 步骤产物暂存（供 onAfterStep 横切持久化读取；步骤体只做函数执行 + 内存写，落库横切后置） ----
    // 键 = 稳定节点 ID（RoundStep.EffectiveNodeId / NodeDefinition.NodeKey），M1 收敛：同名函数多次出现不再覆盖。
    private readonly Dictionary<string, NodeDefinition> _stepNodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, object?>> _stepProps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NodeInputSnapshot> _stepInputs = new(StringComparer.Ordinal);
    // 执行器返回记录（D16 记录保真）：电路后端按声明序收集，禁止按 step 三元组重建（重建会丢 InjectedKeys/时间/错误字段）。
    private readonly Dictionary<string, NodeExecutionRecord> _stepRecords = new(StringComparer.Ordinal);

    // ---- 已持久化节点端口登记（供终态信封补漏判定：横切已写则不再补写，消除 R1 双写） ----
    private readonly HashSet<string> _persistedPorts = new(StringComparer.Ordinal);

    /// <summary>重复登记计数（R1 双写结构事实；替代 Debug.Assert —— 发布态同样可观测，禁静默）。</summary>
    public int DuplicatePersistRegistrations { get; private set; }

    /// <summary>登记某节点端口已由步骤横切持久化（Persist 成功后调用；终态信封据此跳过重复写）。
    /// R1 收敛：同一轮内同一节点端口至多登记一次 —— 重复登记计入 <see cref="DuplicatePersistRegistrations"/> 供调用方可见化。</summary>
    public void MarkPersistedPort(string nodeKey, string port)
    {
        if (!_persistedPorts.Add(NodePortKeys.Format(nodeKey, port)))
            DuplicatePersistRegistrations++;
    }

    /// <summary>查询某节点端口是否已由步骤横切持久化（false = 需终态信封补写兜底，如 guard_output 被 CanExecute 跳过）。</summary>
    public bool IsPortPersisted(string nodeKey, string port)
        => _persistedPorts.Contains(NodePortKeys.Format(nodeKey, port));

    /// <summary>记录当前步骤执行产物 + 入参溯源（步骤体调用；供 onAfterStep 持久化横切消费，消除溯源在落库后置时的丢失）。</summary>
    public void RecordStep(string stepName, NodeDefinition node, Dictionary<string, object?> props, NodeInputSnapshot input,
        NodeExecutionRecord? record = null)
    {
        _stepNodes[stepName] = node;
        _stepProps[stepName] = props;
        _stepInputs[stepName] = input;
        if (record is not null) _stepRecords[stepName] = record;
    }

    /// <summary>本轮已执行步骤键（只读；E1 步次闭合 / E2·E3 失败载荷的判据载体）。</summary>
    public IReadOnlyCollection<string> ExecutedSteps => _stepProps.Keys;

    /// <summary>取步骤产物 + 入参溯源；步骤未执行/已无记录返回 false。</summary>
    public bool TryGetStep(string stepName, out NodeDefinition? node, out IReadOnlyDictionary<string, object?> props, out NodeInputSnapshot? input)
    {
        node = _stepNodes.TryGetValue(stepName, out var n) ? n : null;
        props = _stepProps.TryGetValue(stepName, out var p) ? p : null!;
        input = _stepInputs.TryGetValue(stepName, out var i) ? i : null;
        return node != null && props != null && input != null;
    }

    /// <summary>枚举本轮全部已执行步骤快照（节点 + 端口产物 + 入参溯源）。顺序即步骤执行序（_stepNodes 插入序）。</summary>
    public IReadOnlyList<(string StepName, NodeDefinition Node, IReadOnlyDictionary<string, object?> Props, NodeInputSnapshot Input)> EnumerateSteps()
    {
        var list = new List<(string, NodeDefinition, IReadOnlyDictionary<string, object?>, NodeInputSnapshot)>();
        foreach (var name in _stepNodes.Keys)
        {
            if (!_stepProps.TryGetValue(name, out var props) ||
                !_stepInputs.TryGetValue(name, out var input) ||
                input is null) continue;
            list.Add((name, _stepNodes[name], props, input));
        }
        return list;
    }
    /// <summary>
    /// 按 <see cref="RoundSpec.Steps"/> 声明序返回执行器原始记录（D16）：记录逐字段保真
    /// （InjectedKeys / 时间 / 错误字段不重建）；未执行步骤不产记录。
    /// </summary>
    public IReadOnlyList<NodeExecutionRecord> RecordsInDeclarationOrder(RoundSpec spec)
    {
        var list = new List<NodeExecutionRecord>(_stepRecords.Count);
        foreach (var step in spec.Steps)
        {
            if (_stepRecords.TryGetValue(step.EffectiveNodeId, out var record))
                list.Add(record);
        }
        return list;
    }

}
