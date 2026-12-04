using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Operation.DataStoreDriven.Abstractions;
using Operation.DataStoreDriven.Core;
using Operation.HierarchyMethod.Abstractions;
using Share.Foundations.Diagnostics;
using Operation.HierarchyMethod.Center;
using Operation.HierarchyMethod.Nodes;
using Operation.HierarchyMethod.Nodes.Instances;
using Share.TaskStatusPool.Loops;
using Operation.HierarchyMethod.Nodes.Relations;
using Operation.HierarchyMethod.Nodes.Workflows;
using Operation.LoopFoldMethod.Reference.Gateways;
using Operation.WorkFlowMethod.Nodes.Contracts;
using ParameterResolver.KeyMapping;
using Plate.JsonMethod.Serialization;
using Share.HierarchySupport;
using UniversalWorkflowFramework.StorageFramework.Abstractions;
using WorkFlowMethod.Skeletons.NodeProcess.Execution;
using WorkFlowMethod.Skeletons.NodeProcess.KeyMapping;

using Modules.Node.Ports;
using Modules.Pipeline.StepExec;

namespace Operation.HierarchyMethod.Nodes.Execution
{
    /// <summary>
    /// 节点执行服务 —— 一切逻辑以 workflow 节点为主：
    /// 把 <see cref="RoundStep"/> 构建为 <see cref="NodeDefinition"/>（存储 + 执行单元），
    /// 经 KeyMapping 从「数据空间 + 其他节点输出端口」解析入参、调用注册函数、
    /// 把结果作为该节点的输出端口持久化到 <see cref="INodeOutputStore"/>（节点为存储基底）。
    /// 增强路径：KeyMapping（节点逻辑）分类写 SQL（<see cref="IKeyMappingStore"/>）；
    /// 节点关系（业务节点写透镜像 + KeyMapping↔节点 / 节点↔节点边）经引用自动落地守卫
    /// （<see cref="IReferenceMaintenance"/> + <see cref="WriteGuardPort"/>，不手写建边）。
    /// </summary>
    public sealed class NodeStepExecutionService
    {
        private readonly INodeOutputStore? _store;
        private readonly NodeReadView? _readView;
        private readonly INodeStore? _nodes;
        private readonly IKeyMappingStore? _keyMappings;
        private readonly Func<CancellationToken, Task<ITransaction>>? _beginTransaction;
        private readonly IReferenceMaintenance? _grounding;
        private readonly NodeRelationGateway? _relationGateway;
        // 缺失处置姿态（装配期一处选定，M2 单一 owner）：缺失处置单源（Reduced 静默 / 其余诊断可见化），调用点零判空。
        private readonly Operation.HierarchyMethod.Nodes.Linkage.FlowPosture _posture;
        private readonly string _workflowId;
        // 阶段二：函数调用端口（解耦 WorkFlowMethod/WorkflowContext 直调；默认 canonical 兜底，行为与旧直调一致）。
        private readonly INodeFunctionInvoker _functionInvoker;
        // R3 单一确定性写门：业务节点持久化的唯一汇合点（同步路径与 Outbox 后台共用本单例实例）串行单写 + 有界等待。
        private readonly WriteCoordinator _writeCoordinator;
        // DP-3（W2-0）双写收敛开关（默认关）：开 = 执行期不再扁平写数据空间，读侧改由 ProjectOutputsAsync 自权威投影重算。
        private readonly bool _unifiedStateWrite;
        // 运行时 AssertSingleWriter 注册键：业务节点持久化写目标与其唯一权威写者（固定名，平行实现注册同目标 → fail-fast）。
        private const string PersistWriteTarget = "ur_nodes.persist";
        private const string PersistWriterName = "NodeStepExecutionService.PersistAsync";

        // 收集端口「附加输入源」（可空；默认 null ⇒ 现状零回归）：由 Agent 组合根注入，仅在整包展开
        // （IsCollectToken）时追加非 ur_nodes 事实（P4-2 机制②：过程域 proc.* 节点并入 nodes.* 整包）。
        // 委托签名只用框架类型（CollectedNodePort）⇒ 框架零 Agent 依赖（分层单向）。
        private readonly Func<string, CancellationToken, Task<IReadOnlyList<CollectedNodePort>>>? _additionalCollectSource;

        // 诊断可见化端口（缺省空实现）：由组合根回填具体实现（分层无环——框架不感知 Agent 诊断类型）。
        private readonly IDiagnosticsSink? _diagnostics;

        // 函数结果三态解码端口（可空）：Agent 侧提供错误信封识别；未命中回退现有反射提取（零回归）。
        private readonly IFunctionOutcomeDecoder? _outcomeDecoder;

        public NodeStepExecutionService(
            INodeOutputStore? store,
            string workflowId = NodeKeys.DefaultWorkflowId,
            INodeStore? nodeStore = null,
            IKeyMappingStore? keyMappings = null,
            Func<CancellationToken, Task<ITransaction>>? beginTransaction = null,
            IReferenceMaintenance? grounding = null,
            INodeFunctionInvoker? functionInvoker = null,
            WriteCoordinator? writeCoordinator = null,
            bool unifiedStateWrite = false,
            IDiagnosticsSink? diagnostics = null,
            Operation.HierarchyMethod.Nodes.Linkage.FlowPosture? posture = null,
            // 收集端口「附加输入源」（可空；默认 null ⇒ 现状零回归）：仅在整包展开时追加（P4-2 机制②）。
            Func<string, CancellationToken, Task<IReadOnlyList<CollectedNodePort>>>? additionalCollectSource = null,
            IFunctionOutcomeDecoder? outcomeDecoder = null)
        {
            _store = store;
            _outcomeDecoder = outcomeDecoder;
            // R4 读源收敛：task 作用域单一读源视图（NodeReadView），见 EnumerateInputOutputsAsync——本方法经 ReadView 枚举，
            // 取代「ur_nodes 全量 + 引用图解析」跨库拼读直写；诊断边界（图读 vs ur_nodes 读）经显式解析器重载保留。
            _readView = store != null ? new NodeReadView(store) : null;
            _nodes = nodeStore;
            _keyMappings = keyMappings;
            _beginTransaction = beginTransaction;
            _grounding = grounding;
            // 引用写（权威边 + task 归属边）直连 Reference 门面 NodeRelationGateway；未装配守卫 → null（引用写 no-op）
            _relationGateway = grounding is null ? null : new NodeRelationGateway(grounding, store: null);
            _posture = posture ?? Operation.HierarchyMethod.Nodes.Linkage.FlowPosture.RequireFlow;
            _additionalCollectSource = additionalCollectSource;
            _workflowId = workflowId;
            _functionInvoker = functionInvoker ?? new WorkflowMethodFunctionInvoker(workflowId); // R2 canonical：Center 唯一实现
            // R3：写门缺省自建单实例（同步路径与 Outbox 后台共享本服务实例 → 同门串行）；组合根可注入共享实例并注册 AssertSingleWriter。
            _writeCoordinator = writeCoordinator ?? new WriteCoordinator();
            _unifiedStateWrite = unifiedStateWrite;
            _diagnostics = diagnostics;
            // 运行时 AssertSingleWriter（SEP.DeterministicCoreDisjoint）：声明本服务为业务节点持久化的唯一确定性写路径。
            // 固定写者名 → 同目标多实例（直跑/单测）幂等不炸；出现不同写者平行注册同目标才 fail-fast（平行实现违反单一写者）。
            SingleWriteGuard.AssertSingleWriter(PersistWriteTarget, PersistWriterName);
        }

        public string WorkflowId => _workflowId;

        /// <summary>轮内滚动键（同名冲突豁免：这些键每步都会刷新，冲突属正常推进而非来源歧义）。</summary>
        private static readonly HashSet<string> RollingKeys = new(StringComparer.Ordinal)
        {
            "exec_result", "next_prompt_hint", "decision", "step_count", "reason", "rule", "safe_output", "prompt",
        };

        /// <summary>把声明式 <see cref="RoundStep"/> 构建为 <see cref="NodeDefinition"/>（节点即存储+执行单元）。
        /// 节点主键 = 稳定 NodeId（<see cref="RoundStep.EffectiveNodeId"/>），而非 FuncName —— 同名函数多次出现
        /// （如 collect-analyze-act 的 cline_execute×2）时不再同名覆盖；FuncName 仍保留供按名调用注册函数。</summary>
        public static NodeDefinition BuildNode(RoundStep step, string workflowId = NodeKeys.DefaultWorkflowId)
        {
            var p = RoundStepMapping.Project(step);
            return new NodeDefinition
            {
                NodeKey = p.NodeKey,
                WorkflowId = workflowId,
                FuncName = p.FuncName,
                Symbol = p.NodeKey,
                CallKey = p.FuncName,
                ParameterKeys = p.ParameterKeys,
                ResultKeys = p.ResultKeys,
                InputMapping = p.InputMapping,
                OutputMapping = p.OutputMapping,
                AllowNullResult = p.AllowNullResult,
                NullablePorts = p.NullablePorts,
                ConditionalPorts = step.EffectiveConditionalPorts,
            };
        }

        /// <summary>
        /// 解析节点入参：数据空间快照 + 全节点输出端口 → 经 KeyMapping 映射到节点 ParameterKeys。
        /// 返回入参字典 + 溯源（哪些入参来自哪些上游节点输出端口，供图 NodeToNode 组合边持久化）。
        /// 收集式输入端口（<see cref="NodeExecutionKeys.CollectNodePorts"/>）⇒ 以 token 为键落**整包**
        /// （本作用域全部节点输出源键；仅 provenance 键，数据空间兜底键不入包），整包不产溯源。
        /// </summary>
        public async Task<NodeInputSnapshot> ResolveInputsAsync(
            NodeDefinition node, IDataSpace vars, string? taskKey = null, KeyMappingConfig? globalMapping = null, CancellationToken ct = default)
        {
            var source = new Dictionary<string, object?>(StringComparer.Ordinal);
            var sourceNode = new Dictionary<string, (string Node, string Port)>(StringComparer.Ordinal);

            // ① 节点输出端口优先（节点即存储单元）：{node}.{port} 恒有；
            //    裸 {port} 仅在尚未被任一节点输出占用时加入，避免跨节点裸端口互覆盖（溯源随之填充，保证 NodeToNode 边一致）。
            //    枚举源可过滤：传 taskKey 走 task 作用域，否则显式全量（见 EnumerateInputOutputsAsync）。
            if (_store != null)
            {
                var outputs = await EnumerateInputOutputsAsync(taskKey, ct).ConfigureAwait(false);
                // 复用 G2 单一键空间实现（Modules.Node.Ports.PortKeySpace），不再手写「qualified + 裸端口先到者胜」投影（R-02/D-03）。
                // 枚举序显式按节点键序数序（与 WorkFlowMethod/Modules 同口径 NodeKeyOrdinalComparer），
                // 使裸端口的先到者归属不随存储返回顺序漂移（同一输入恒得同一合并结果）。
                var space = new Modules.Node.Ports.PortKeySpace<object?>();
                foreach (var output in outputs.OrderBy(static o => o.NodeKey, Modules.Node.Projection.NodeKeyOrdinalComparer.Instance))
                    foreach (var (port, value) in output.OutputPorts)
                    {
                        space.TryAdd(output.NodeKey, port, value);
                        space.TryAddBare(output.NodeKey, port, value);
                    }

                foreach (var entry in space.Entries)
                {
                    source[entry.PortKey] = entry.Value;
                    sourceNode[entry.PortKey] = (entry.NodeKey, entry.Port);
                }
            }

            // ② 数据空间兜底：仅填充未被节点输出占用的键（节点输出优先于数据空间）。
            //    D07：同名冲突不再静默遮蔽 —— 裸端口与数据空间值不同即发 port.source-conflict（取值方=node，保持既有语义）。
            foreach (var kv in vars.Snapshot())
            {
                if (kv.Value is null) continue;

                if (source.TryGetValue(kv.Key, out var nodeValue) && sourceNode.TryGetValue(kv.Key, out var origin))
                {
                    if (!object.Equals(nodeValue, kv.Value) && !RollingKeys.Contains(kv.Key))
                    {
                        _diagnostics?.Report("NodeStepExecutionService_ResolveInputs_sourceConflict", new
                        {
                            key = kv.Key,
                            node = origin.Node,
                            port = origin.Port,
                            chosen = "node-port",
                        });
                    }
                    continue;
                }

                source[kv.Key] = kv.Value;
            }

            var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);
            var provenance = new Dictionary<string, (string Node, string Port)>(StringComparer.Ordinal);
            foreach (var key in node.ParameterKeys)
            {
                // ③ 收集式输入端口（nodes.*）：本作用域全部节点输出源键 → 以 token 为键落**整包**入参。
                //    收集范围 = 有 provenance 的源键（数据空间兜底键不入包，防 vars 全量键污染包）；
                //    整包无单一来源 ⇒ 不产 provenance（不参与 NodeToNode 组合边推导）。
                if (NodeExecutionKeys.IsCollectToken(key))
                {
                    var pack = new List<CollectedNodePort>();
                    foreach (var sourceKey in sourceNode.Keys)
                        if (source.TryGetValue(sourceKey, out var pv) && pv != null)
                            pack.Add(new CollectedNodePort(sourceKey, sourceNode[sourceKey].Node, sourceNode[sourceKey].Port, pv));
                    // 附加输入源（P4-2 机制②）：把非 ur_nodes 事实（过程域）并入整包；失败不阻断（可见化）。
                    await AppendAdditionalCollectAsync(pack, taskKey, ct).ConfigureAwait(false);
                    parameters[key] = pack;
                    continue;
                }

                if (source.TryGetValue(key, out var v) && v != null)
                {
                    parameters[key] = v!;
                    if (sourceNode.TryGetValue(key, out var pn)) provenance[key] = pn;
                }
            }

            // 收集 token 非具名键：不入 KeyMapping 目标集（键映射规则对「整包」无意义）。
            var mappedTargets = node.ParameterKeys.Where(k => !NodeExecutionKeys.IsCollectToken(k)).ToList();
            var merged = KeyMappingMerge.MergeMappings(node.InputMapping, globalMapping);
            if (mappedTargets.Count > 0 && merged.Rules.Count > 0 && source.Count > 0)
            {
                var (_, matches) = KeyProcessor.Mapper.MapBatch(source.Keys.ToList(), mappedTargets, merged);
                foreach (var m in matches)
                    if (!parameters.ContainsKey(m.TargetKey) &&
                        source.TryGetValue(m.SourceKey, out var mv) && mv != null)
                    {
                        parameters[m.TargetKey] = mv;
                        if (sourceNode.TryGetValue(m.SourceKey, out var pn)) provenance[m.TargetKey] = pn;
                    }
            }

            return new NodeInputSnapshot(parameters, provenance);
        }

        /// <summary>
        /// 追加「附加输入源」到整包（P4-2 机制②）：把非 ur_nodes 事实（如过程域 <c>proc.*</c>）并入 <c>nodes.*</c>。
        /// 可见化优先 —— 附加源失败/空 ⇒ 不阻断整包（保留既有条目）+ 诊断一条；按 <c>Key</c> 去重（既有条目优先）。
        /// </summary>
        private async Task AppendAdditionalCollectAsync(
            List<CollectedNodePort> pack, string? taskKey, CancellationToken ct)
        {
            if (_additionalCollectSource is null || string.IsNullOrWhiteSpace(taskKey)) return;

            IReadOnlyList<CollectedNodePort> extra;
            try
            {
                extra = await _additionalCollectSource(taskKey!, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _diagnostics?.Report("NodeStepExecutionService_AdditionalCollectSource_failed",
                    new { taskKey, errorType = ex.GetType().Name, error = ex.Message });
                return;
            }

            if (extra is null || extra.Count == 0) return;
            var seen = new HashSet<string>(pack.Select(p => p.Key), StringComparer.Ordinal);
            foreach (var item in extra)
            {
                if (item is null || !seen.Add(item.Key)) continue;
                pack.Add(item);
            }
        }

        /// <summary>
        /// 输入枚举源（读量由调用点显式声明，对齐 MCP「复合节点引用关系」task 作用域寻址）：
        /// 传 taskKey ⇒ <see cref="NodeReadScope.ByTask"/> 经 cross_db_link 边只取本 task 归属节点输出，根除跨 task 污染；
        /// 无 taskKey ⇒ 显式 <see cref="NodeReadScope.Full"/>（直跑/单测兼容面，不再依赖「空 key 隐式全量」）。过滤枚举结果为空（如首轮尚无归属边）→ 空源。
        /// </summary>
        private async Task<IReadOnlyList<NodeOutput>> EnumerateInputOutputsAsync(string? taskKey, CancellationToken ct)
        {
            if (_readView is null) return Array.Empty<NodeOutput>(); // 未装配节点输出存储 → 空源
            // 诊断：进入读源边界（若卡死在任一存储读，此条在而后续某条缺失 → 精确定位读锁归属）。
            _diagnostics?.Report("NodeStepExecutionService_ResolveInputs_enumerateStart", new { taskKey = taskKey ?? "", workflowId = _workflowId });
            // 显式解析器（R4 读源经 NodeReadView）：仅装配引用守卫时提供，内部在图读后打点
            // （缺此条 = 卡图读 GetMemberNodeKeysAsync）；无守卫 → ByTask 直接抛（ERR-02 接线缺口可见化）。
            Func<string, string, CancellationToken, Task<IReadOnlyCollection<string>>>? resolver =
                _grounding is null ? null : async (tk, wf, t) =>
                {
                    var keys = await _grounding!.GetMemberNodeKeysAsync(tk, wf, t).ConfigureAwait(false);
                    _diagnostics?.Report("NodeStepExecutionService_ResolveInputs_graphKeysDone", new { taskKey = tk, keyCount = keys.Count });
                    return keys;
                };
            var scope = string.IsNullOrWhiteSpace(taskKey) ? NodeReadScope.Full : NodeReadScope.ByTask(taskKey!);
            var outputs = await _readView.ListOutputsAsync(_workflowId, scope, resolver, ct).ConfigureAwait(false);
            // 诊断：SQLite ur_nodes 读（经 ReadView）已返回；此条缺失 = 卡 ur_nodes 读 EnumerateOutputsAsync。
            _diagnostics?.Report("NodeStepExecutionService_ResolveInputs_urNodesDone", new { workflowId = _workflowId, count = outputs.Count });
            return outputs;
        }

        /// <summary>
        /// 执行节点（纯函数 + 内存写，D2 解耦持久化）：调用注册函数（统一经 <see cref="INodeFunctionInvoker"/>）→
        /// 提取结果端口 → 扁平兼容写入数据空间（原键，P3）。**不做任何落库**——持久化由 <see cref="PersistAsync"/> 在步骤后横切执行。
        /// </summary>
        public async Task<Dictionary<string, object?>> ExecuteAsync(
            NodeDefinition node, IDataSpace vars, NodeInputSnapshot input, CancellationToken ct)
            => (await ExecuteWithOutcomeAsync(node, vars, input, ct).ConfigureAwait(false)).Ports
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        /// <summary>
        /// 执行节点并返回**三态结果**（Produced/Failed/Skipped）：解码器先于反射提取运行；
        /// Failed 直接抛 <see cref="RoundFailureException"/>（错误码说真话），Skipped 交执行器登记为合法跳过。
        /// </summary>
        public async Task<FunctionOutcome> ExecuteWithOutcomeAsync(
            NodeDefinition node, IDataSpace vars, NodeInputSnapshot input, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            // 阶段二：函数调用统一经 INodeFunctionInvoker（解耦 WorkFlowMethod/WorkflowContext 直调），参数经 FunctionContext 语义。
            // Dictionary 为不变泛型，Dictionary<string,object> 不能赋给 Dictionary<string,object?> → 用 ToDictionary 显式投影为可空值域。
            var parameters = input.Parameters.ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal);
            // 唯一调用走廊（9.3 §三 / S3 目标入口）：handler(InvokeAsync) 经 StepExec 顺序中间件栈执行 ——
            // Observability（invokeStart/funcReturned 观测+计时，I2 横切收敛，同 msgId/字段/时序 → 行为等价，
            // 并保持「有 invokeStart 缺 funcReturned = 卡 handler 内部」的卡死诊断判定口径）→ StepTimeout（I3 单步超时，
            // ctx.StepTimeout 未置位 = 直跑）。后续横切（LLM 门/资源预热/错误归一）可插拔加入，不改调用方。
            var result = await StepExec.InvokeAsync(
                new StepExecContext(node.FuncName, node.NodeKey),
                token => _functionInvoker.InvokeAsync(node.FuncName, parameters, token),
                ct,
                new[]
                {
                    // Observability 经日志插槽回填组合根日志门面（框架内核零 Agent 日志依赖；logKey 归一为两次打点前缀）。
                    StepExecMiddlewares.Observability("NodeStepExecutionService_ExecuteAsync", (key, data) => _diagnostics?.Report(key, data)),
                    StepExecMiddlewares.StepTimeout(),
                }).ConfigureAwait(false);

            var outcome = DecodeOutcome(node, result);
            if (outcome.Kind == FunctionOutcomeKind.Failed)
            {
                var failure = outcome.Failure!;
                if (string.IsNullOrWhiteSpace(failure.FailedStep) || failure.FailedStep == "<step>")
                    failure = failure with { FailedStep = node.NodeKey };
                throw new RoundFailureException(failure);
            }

            var props = outcome.Ports;

            // E4 运行期契约（M5：判据上报 + 动作归口）：声明 outport 必须实际产出。
            // 判据唯一实现 = RoundContractJudge.JudgeStep（Judgment 内核）；本层只上报 Verdict 事实，不 throw。
            if (outcome.Kind == FunctionOutcomeKind.Produced
                && outcome.Rejection is null
                && node.ResultKeys.Count > 0)
            {
                var verdict = RoundContractJudge.JudgeStep(node, props, outcome.Rejection);
                if (verdict.HasViolations)
                {
                    outcome = outcome with { ContractVerdict = verdict };
                }
            }

            // 扁平兼容写入数据空间（供后续步骤直接读原键；P3 拷贝语义）。
            // DP-3（开关开）：停写 —— 同一事实单写 ur_nodes（权威），读侧由 ProjectOutputsAsync 自权威回填。
            if (!_unifiedStateWrite && outcome.Kind == FunctionOutcomeKind.Produced)
            {
                foreach (var key in node.ResultKeys)
                    if (props.TryGetValue(key, out var v) && v is not null)
                        vars.Set(key, v);
            }

            return outcome;
        }

        /// <summary>三态解码：解码器先命中；未命中回退反射提取（null + 声明 outport ⇒ function-missing，禁静默）。</summary>
        private FunctionOutcome DecodeOutcome(NodeDefinition node, object? raw)
        {
            if (_outcomeDecoder is not null
                && _outcomeDecoder.TryDecode(raw, out var decoded)
                && decoded is not null)
            {
                return decoded;
            }

            if (raw is null && node.ResultKeys.Count > 0 && !node.AllowNullResult)
            {
                return FunctionOutcome.Failed(RoundFailure.FunctionMissing(
                    node.NodeKey, Array.Empty<string>(),
                    $"函数无返回值且无三态声明（node={node.NodeKey}）"));
            }

            return FunctionOutcome.Of(ExtractProps(node, raw));
        }

        /// <summary>
        /// 投影重算（DP-3 收敛点 1，仅开关开时消费）：自权威（ur_nodes 节点输出端口）读回本节点产出，
        /// 回填数据空间扁平键 —— 使读侧（后续步骤 / 轮内消费者）不依赖执行期扁平写入，写侧保持单写。
        /// 未装配存储 / 读回为空 / 值解码失败 → 静默跳过（读侧回退既有语义，不阻断执行）。
        /// </summary>
        public async Task ProjectOutputsAsync(NodeDefinition node, IDataSpace vars, CancellationToken ct)
        {
            if (!_unifiedStateWrite || _store is null) return;
            var output = await _store.TryGetNodeOutputAsync(_workflowId, node.NodeKey, ct).ConfigureAwait(false);
            if (output is null) return;
            foreach (var key in node.ResultKeys)
                if (output.OutputPorts.TryGetValue(key, out var v) && v is not null)
                    vars.Set(key, v);
        }

        /// <summary>
        /// 持久化节点输出（步骤后横切后置，D2 解耦）：全部结果以节点输出端口持久化（ur_nodes，节点为基底）
        /// + 节点元数据落盘（KeyMapping 分类写 SQL + 引用层自动落地图关系）。
        /// 由 <see cref="RoundStepInvoker.PersistStepAsync"/> 经 StaticAsyncPipeline.onAfterStep 调用；
        /// 失败由横切层单独归类、不翻转业务 ok。
        /// </summary>
        public Task PersistAsync(
            NodeDefinition node, IReadOnlyDictionary<string, object?> props, NodeInputSnapshot input, string? taskKey,
            CancellationToken ct, string? executionId = null)
        {
            ct.ThrowIfCancellationRequested();
            // R3 单一确定性写门：业务节点持久化（ur_nodes 输出 + KeyMapping 分类写 + 引用边）全经 WriteCoordinator 串行单写——
            // 同步路径（OnAfterStepAsync）与 Outbox 后台共用同一写门，杜绝跨路径并发写持锁/读-改-写竞态（锁卡死 → StoreTimeoutException 自证）。
            return _writeCoordinator.RunWriteAsync(
                $"persist:{node.NodeKey}",
                t => PersistCoreAsync(node, props, input, taskKey, t, executionId),
                ct: ct);
        }

        /// <summary>
        /// 节点输出端口单点写入口（非步骤路径复用：终态信封 guard_output/cline_execute 补写）。
        /// 与 <see cref="PersistAsync"/> 共用同一 <see cref="WriteCoordinator"/> 实例与目标命名（persist:{nodeKey}），
        /// 消除调用方直写 <see cref="INodeOutputStore"/> 的旁路（DP-1 / SEP.DeterministicCoreDisjoint：同一事实单一写路径）；
        /// 空值守卫仍由存储层统一承担。未装配节点输出存储 → 不阻断（增强路径可空）。
        /// </summary>
        public Task WritePortAsync(string nodeKey, string port, object? value, CancellationToken ct = default)
        {
            if (_store is null) return Task.CompletedTask;
            return _writeCoordinator.RunWriteAsync(
                $"persist:{nodeKey}",
                t => WritePortCoreAsync(_workflowId, nodeKey, port, value, t),
                ct: ct);
        }

        private Task WritePortCoreAsync(string workflowId, string nodeKey, string port, object? value, CancellationToken ct)
            => WritePortCoreAsync(workflowId, nodeKey, port, value, ct, null);

        private Task WritePortCoreAsync(
            string workflowId, string nodeKey, string port, object? value, CancellationToken ct, string? executionId)
            => _store!.WriteOutputAsync(workflowId, nodeKey, port, value, executionId, ct);

        /// <summary>
        /// 轮次产物整批落库（非步骤路径复用，CP-1 配套）：会话/折叠链路无步骤暂存（<see cref="NodeRoundContext"/>），
        /// 只持有轮次产出快照 <see cref="NodeExecutionRecord"/> 列表 —— 逐节点写输出端口（ur_nodes，经同一
        /// <see cref="WriteCoordinator"/> 单写门与 <c>persist:{nodeKey}</c> 目标命名）+ 业务节点行 + 引用/归属边。
        /// <para>与 <see cref="PersistAsync"/> 共用同一写门（禁第二写路径）；输出端口写失败单独归类、不吞（由上抛由调用方裁决）。</para>
        /// <para>端口写循环与步骤路径（<see cref="WriteNodeOutputsAsync"/>）**语义不同故不合并**：步骤路径的输出端口 + KeyMapping
        /// 并入同一 SQLite 事务（见 <see cref="PersistNodeOutputsAndKeyMappingsAsync"/>，需直写），本路径无事务、逐端口经写门单写。</para>
        /// </summary>
        /// <param name="records">本轮各步产出快照（NodeKey 空者跳过；无任何非空产出端口者跳过）。</param>
        /// <param name="taskKey">task→node 归属边键（空 = 不建归属边）。</param>
        /// <param name="ct">取消令牌。</param>
        public async Task<RoundPersistResult> PersistRoundAsync(
            IReadOnlyList<NodeExecutionRecord> records, string? taskKey = null, CancellationToken ct = default)
        {
            if (records is null) return RoundPersistResult.Empty;

            var persisted = new List<PersistedNodeRef>();
            var skipped = new List<NodePersistSkip>();
            foreach (var record in records)
            {
                ct.ThrowIfCancellationRequested();
                // 空键守卫：不造无主键节点（脏记录可见化）。
                if (string.IsNullOrWhiteSpace(record.NodeKey))
                {
                    skipped.Add(new NodePersistSkip(record.NodeKey ?? string.Empty, record.InstanceKey, NodePersistSkipReasons.EmptyNodeKey));
                    continue;
                }
                // 空端口守卫（E5）：无任何非空产出的记录不落库 —— 不造「无产出空节点」（空结果语义见 InitialStateNullity）。
                if (record.OutputPorts is not { Count: > 0 } || !record.OutputPorts.Any(kv => kv.Value is not null))
                {
                    skipped.Add(new NodePersistSkip(record.NodeKey, record.InstanceKey, NodePersistSkipReasons.EmptyPorts));
                    continue;
                }

                // 实例身份（F1）：记录未带实例键（旧 runner）⇒ 按任务键补齐；合成存储主键（唯一构造点）。
                var instanceKey = string.IsNullOrWhiteSpace(record.InstanceKey) ? taskKey : record.InstanceKey;
                var storageKey = NodeInstanceRef.StorageKeyOf(record.NodeKey, instanceKey);
                // 写命名空间取记录自述工作流（缺失才回落服务缺省）：禁止以调用方身份回填他域产物（ERR-05）。
                var writeWf = string.IsNullOrWhiteSpace(record.WorkflowId) ? _workflowId : record.WorkflowId!;
                var writtenPorts = new List<string>();
                try
                {
                    // 与步骤路径共用同一写门（禁止第二写路径）：端口 + 节点行 + 引用边同批串行，避免读改写竞态（R-05）。
                    await _writeCoordinator.RunWriteAsync(
                        $"persist:{storageKey}",
                        async t =>
                        {
                            foreach (var (port, value) in record.OutputPorts)
                                if (value is not null)
                                {
                                    await WritePortCoreAsync(writeWf, storageKey, port, value, t, record.ExecutionId).ConfigureAwait(false);
                                    writtenPorts.Add(port);
                                }

                            // 业务节点行 + 引用/归属边：以最小 NodeDefinition 复用引用落地实现（不复制建边逻辑）。
                            if (_nodes is not null || _relationGateway is not null)
                            {
                                var node = new NodeDefinition
                                {
                                    NodeKey = storageKey,
                                    WorkflowId = writeWf,
                                    Symbol = record.NodeKey,
                                    ResultKeys = record.OutputPorts.Keys.ToList(),
                                };
                                var input = new NodeInputSnapshot(
                                    new Dictionary<string, object?>(StringComparer.Ordinal), record.Provenance);
                                await PersistNodeReferencesAsync(node, input, taskKey, writeWf, t).ConfigureAwait(false);
                            }
                        },
                        ct: ct).ConfigureAwait(false);

                    var nodeType = _nodes is not null || _relationGateway is not null ? NodeTypes.Node : "output";
                    // 只有真正写入的记录进入归属集合（I2：attributed ≡ persisted）。
                    persisted.Add(new PersistedNodeRef(
                        NodeInstanceRef.Create(record.ContainerKey ?? taskKey, writeWf, record.NodeKey, instanceKey),
                        nodeType,
                        storageKey));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // 单条隔离：失败可见化 + 记 skipped，不污染其它节点（归属边据此排除该节点）。
                    skipped.Add(new NodePersistSkip(record.NodeKey, instanceKey, NodePersistSkipReasons.WriteFailed));
                    _diagnostics?.Report("NodeStepExecutionService_roundPersist_failed", new
                    {
                        nodeKey = record.NodeKey,
                        instanceKey,
                        storageKey,
                        workflowId = writeWf,
                        // 本路径无事务，已写端口不可回滚：显式标注部分落库（ERR-05）。
                        writtenPorts = writtenPorts.ToArray(),
                        errorClass = ErrorClassifier.ClassifyError(ex).ToString(),
                        error = ex.Message,
                    });
                }
            }

            return new RoundPersistResult(persisted, skipped);
        }

        private async Task PersistCoreAsync(
            NodeDefinition node, IReadOnlyDictionary<string, object?> props, NodeInputSnapshot input, string? taskKey,
            CancellationToken ct, string? executionId = null)
        {
            ct.ThrowIfCancellationRequested();

            // R4 收敛（同库事务合并）：节点输出端口写（ur_nodes NodeType=output）+ KeyMapping 分类写（SQL）
            // 并入同一 SQLite 事务一次 commit——消除"产出落库成功但映射失败"的中间态，ur_nodes 侧原子。
            // 注入事务工厂（AgentOrchestrator 注入 BeginTransactionAsync，返回非空 ITransaction）时包事务；未注入 → 逐条直写。
            await PersistNodeOutputsAndKeyMappingsAsync(node, props, ct, executionId).ConfigureAwait(false);

            // 入参内容摘要（单飞复用键）：与端口写同载荷、同写门；旧行可空（不改 schema/不新增列）。
            if (props.Any(static kv => kv.Value is not null) && _store is INodeOutputMetadataWriter metadataWriter)
            {
                var digest = NodeInputDigest.Compute(_workflowId, node.NodeKey, input.Parameters);
                if (!string.IsNullOrWhiteSpace(digest))
                    await metadataWriter.WriteInputDigestAsync(_workflowId, node.NodeKey, digest, ct).ConfigureAwait(false);
            }

            // 引用层自动落地（跨介质，无单库原子性）：业务节点写透镜像（wf.node）+ 边推导统一写入，最终一致 + 对账兜底。
            if (_nodes != null || _grounding != null)
                await PersistNodeReferencesAsync(node, input, taskKey, _workflowId, ct).ConfigureAwait(false);
        }

        /// <summary>节点输出端口写 + KeyMapping 分类写（同库 agent.db）并入同一 SQLite 事务一次 commit（消除 R4 事务碎片）。</summary>
        private async Task PersistNodeOutputsAndKeyMappingsAsync(
            NodeDefinition node, IReadOnlyDictionary<string, object?> props, CancellationToken ct, string? executionId = null)
        {
            var hasOutputs = _store != null && props.Any(kv => kv.Value != null);
            var hasMappings = _keyMappings != null && (node.InputMapping != null || node.OutputMapping != null);
            if (!hasOutputs && !hasMappings) return;

            if (_beginTransaction is not null)
            {
                var tx = await _beginTransaction(ct).ConfigureAwait(false);
                if (tx is not null)
                {
                    await using (tx)
                    {
                        if (hasOutputs) await WriteNodeOutputsAsync(node, props, ct, executionId).ConfigureAwait(false);
                        if (hasMappings) await SaveKeyMappingsAsync(node, ct).ConfigureAwait(false);
                        await tx.CommitAsync().ConfigureAwait(false);
                    }
                    return;
                }
            }
            // 未注入事务工厂 / 工厂返回 null → 逐条直写（兼容无持久化装配路径）
            if (hasOutputs) await WriteNodeOutputsAsync(node, props, ct, executionId).ConfigureAwait(false);
            if (hasMappings) await SaveKeyMappingsAsync(node, ct).ConfigureAwait(false);
        }

        /// <summary>节点即存储单元：全部结果以节点输出端口持久化（可按节点检索复用）。</summary>
        private async Task WriteNodeOutputsAsync(
            NodeDefinition node, IReadOnlyDictionary<string, object?> props, CancellationToken ct, string? executionId = null)
        {
            if (_store == null) return;
            foreach (var (port, value) in props)
                if (value != null)
                    await _store.WriteOutputAsync(node.WorkflowId, node.NodeKey, port, value, executionId, ct).ConfigureAwait(false);
        }

        private async Task SaveKeyMappingsAsync(NodeDefinition node, CancellationToken ct)
        {
            var key = KeyMappingKeys.NodeLevelKey(_workflowId, node.NodeKey);
            // 序列化动作单源 = Plate.JsonMethod；选项=BCL 默认（保持既有键映射 JSON 形态逐字不变）。
            if (node.InputMapping != null)
                await _keyMappings!.SaveAsync(KeyMappingCategory.NodeInput, key,
                    JsonSerializationService.Instance.Serialize(node.InputMapping, JsonSerializerFactory.BclDefault), ct).ConfigureAwait(false);
            if (node.OutputMapping != null)
                await _keyMappings!.SaveAsync(KeyMappingCategory.NodeOutput, key,
                    JsonSerializationService.Instance.Serialize(node.OutputMapping, JsonSerializerFactory.BclDefault), ct).ConfigureAwait(false);
        }

        /// <summary>引用层自动落地：业务节点写透基础节点库（NodeType=node，携带关系状态 RelationsJson）→ 经守卫写入权威边集。
        /// 「有守卫走守卫、无守卫跳过」由装配期注入决定，不依赖具体装饰器类型（WriteGuardPort）；守卫 reconcile 幂等，
        /// 即便节点库自身已写透对账也无副作用（收敛到同一权威边集）。引用写（②③）收敛至 Agent.Reference 门面。</summary>
        private async Task PersistNodeReferencesAsync(
            NodeDefinition node, NodeInputSnapshot input, string? taskKey, string workflowId, CancellationToken ct)
        {
            var hasMapping = node.InputMapping != null || node.OutputMapping != null;
            var relationsJson = NodeRelationGateway.SerializeRelations(hasMapping, input.Provenance);
            var edges = NodeRelationGateway.DeriveEdgesForNode(workflowId, node.NodeKey, hasMapping, input.Provenance);

            // ① 业务节点 → 基础节点库（NodeType=node，携带关系状态）：存储侧留 Core；写透守卫（WriteGuardPort）PutAsync 后
            //    自动镜像内容跟随（wf.node 图资源，upsert）+ 依 RelationsJson 对账收敛边；原始 INodeStore 则仅落节点库。
            //    F-63 形态事实（取证）：ur_nodes 业务节点为**单形** —— NodeType=node + BusinessNodePayload{Symbol, Outputs}，
            //    输出端口由 NodeOutputStore.WriteOutputAsync 内嵌写、读侧 EnumerateOutputsAsync 亦只枚举 NodeType=node；
            //    本方法读-改-写**只改** Symbol/RelationsJson：业务载荷走 DecodeBusiness→EncodeBusiness 并原样保留 Outputs，
            //    非业务载荷（API node.write 通用 JSON / 数组 / 标量）原样保留、不参与往返（ERR-07）。
            if (_nodes != null)
            {
                var existing = await _nodes.GetAsync(node.NodeKey, ct).ConfigureAwait(false);
                var existingPayloadText = existing is null
                    ? null
                    : Plate.DslMethod.Usharp.UsharpValueJson.ToPayloadText(existing.Payload);
                // 形态闸门（ERR-07）：仅业务载荷允许 Decode→Encode 往返改写 Symbol；其它载荷（API node.write 的通用
                // JSON / 数组 / 标量）原样保留，否则会被解码为空业务载荷后覆写、整段丢失。
                Plate.DslMethod.Usharp.UsharpValue? payload;
                if (existing is null)
                {
                    payload = Plate.DslMethod.Usharp.UsharpValueJson.ParseOrString(
                        global::Operation.HierarchyMethod.Nodes.NodeOutputCodec.EncodeBusiness(
                            new global::Operation.HierarchyMethod.Nodes.BusinessNodePayload { Symbol = node.Symbol }));
                }
                else if (global::Operation.HierarchyMethod.Nodes.NodeOutputCodec.IsBusinessPayload(existingPayloadText))
                {
                    var business = global::Operation.HierarchyMethod.Nodes.NodeOutputCodec.DecodeBusiness(existingPayloadText);
                    business.Symbol = node.Symbol;
                    payload = Plate.DslMethod.Usharp.UsharpValueJson.ParseOrString(
                        global::Operation.HierarchyMethod.Nodes.NodeOutputCodec.EncodeBusiness(business));
                }
                else
                {
                    payload = existing.Payload;
                }

                await _nodes.PutAsync(new NodeRecord
                {
                    NodeKey = node.NodeKey,
                    NodeType = NodeTypes.Node,
                    ThreadId = workflowId,
                    Status = "executed",
                    Payload = payload,
                    Relations = string.IsNullOrWhiteSpace(relationsJson) ? null : Plate.DslMethod.Usharp.UsharpValueJson.ParseOrString(relationsJson),
                }, ct).ConfigureAwait(false);
            }

            // ② 权威边集写入 + ③ task 归属边：引用侧直连 NodeRelationGateway（未装配守卫 → no-op）。
            //    ② 当节点库为写透守卫（WriteGuardPort）时，PutAsync 已依 RelationsJson 完成图镜像 + 权威边推导（单点，
            //    不再重复建边）；仅当节点库非守卫但注入引用守卫时，门面显式写权威边保持等价（防御性回退）。
            //    ③ task 归属边为独立加法路径（不并入数据流权威边集，避免删残留误删本归属边）；taskKey 缺失跳过。
            if (_relationGateway is not null)
            {
                await _relationGateway.WriteRelationsAsync(
                    workflowId, node.NodeKey, edges, isWriteThroughStore: _nodes is WriteGuardPort, ct).ConfigureAwait(false);
            }

            // ③ task 归属边（cross_db_link）已归流（UMF · M2）：本逐节点路径不再写归属边。
            //    唯一触发 = 轮末沉淀流（fn=link_nodes → IMountPort，Trigger=round.settled），
            //    避免同轮「逐点 + 批量」双触发；直跑无轮末时由上层显式 Live 挂载补齐（禁止在此静默回退）。
            //    taskKey 保留仅为调用面兼容，本方法不再消费（下批删除参数）。
            _ = taskKey;
        }

        /// <summary>
        /// 提取结果端口：端口准入/值投影**单源 = <see cref="NodeResultExtractor"/>**（声明优先 + 特化整写 + 反射兜底 + 缺口可见化），
        /// 本方法仅保留「标量单端口」短路（治 <c>string</c> 索引器 <c>Chars</c> 反射必抛的整步失败，见 D1）。
        /// </summary>
        public static Dictionary<string, object?> ExtractProps(NodeDefinition node, object? result)
        {
            var props = new Dictionary<string, object?>(StringComparer.Ordinal);
            // 执行器返回 null → 无产出端口（空结果，对齐 InitialStateNullity/RepeatedCallStable 语义）。
            if (result is null) return props;

            // 标量结果（无「端口形态属性」可枚举）：仅当节点恰声明**一个**出端口时按该端口定名。
            // 不落 NodeResultExtractor（其对简单值留默认端口给调用方，而本方法调用方 = 执行编排，无默认端口承接）——
            // `string` 的公开属性只有 `Length` / `Chars`（索引器），反射 `GetValue` 必抛 TargetParameterCountException
            // （"Parameter count mismatch."）⇒ 整步失败、端口全丢（P0 修复点，回归锁 = ExtractProps_ScalarStringResult_*）。
            if (IsScalarResult(result.GetType()))
            {
                if (node.ResultKeys.Count == 1) props[node.ResultKeys[0]] = result;
                return props;
            }

            // 非标量：唯一单源（消除与 NodeResultExtractor 的反射/特化双实现）：特化注册 → 定向整写；
            // 声明 ResultKeys → 定向命中；未声明 → 成员推断（均带可见化诊断）。
            return NodeResultExtractor.ExtractResultKeys(node.ResultKeys, result);
        }

        /// <summary>标量/值类型结果判定（端口形态约定之外：无可命名的公开端口属性）。</summary>
        private static bool IsScalarResult(Type type)
            => type.IsPrimitive || type.IsEnum
               || type == typeof(string) || type == typeof(decimal)
               || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(Guid);
    }
}
