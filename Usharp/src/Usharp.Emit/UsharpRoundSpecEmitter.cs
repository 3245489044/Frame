using Operation.HierarchyMethod.Nodes.Workflows;
using Usharp.Semantics;
using Usharp.Syntax;

namespace Usharp.Emit;

/// <summary>
/// <c>[Flow]</c> → <see cref="RoundSpec"/> 发射器：步骤键 → <c>[Node]</c> 可执行体（<c>fn/inports/outports</c>）
/// → <c>RoundStep(FuncName, ParameterKeys, ResultKeys, NodeId=步骤键)</c>，并附链转移表。
/// <para>成功准则经 <c>[Flow]</c> 的 <c>success=</c> 字段声明（缺省 decision），口径与既有骨架加载器一致。</para>
/// <para>原 C1（<c>on_success</c> 之外的分支被静默截断）在语言侧由 US1005/US1006（闸A）编译期拦下；本层只发射链本身。</para>
/// </summary>
public static class UsharpRoundSpecEmitter
{
    /// <summary>发射指定流为骨架契约（未声明 / 步骤缺 <c>[Node]</c> 时产出 error 诊断且不产 Spec）。</summary>
    public static UsharpFlowEmitResult Emit(UsharpCompilation compilation, string flowId)
    {
        ArgumentNullException.ThrowIfNull(compilation);

        var diagnostics = new List<UsharpDiagnostic>();
        var found = UsharpEmit.Document(
            compilation.Flows,
            flowId,
            flow => flow.FlowId,
            UsharpCodes.FlowNotDeclared,
            $"[Flow] '{flowId}' 未声明（本编译可发射的流：{string.Join(", ", compilation.Flows.Select(f => f.FlowId))}）",
            compilation.Documents.FirstOrDefault()?.FilePath ?? "(request)",
            flow => Project(compilation, flow, diagnostics));

        return found.Value is null
            ? new UsharpFlowEmitResult(null, null, found.Diagnostics)
            : new UsharpFlowEmitResult(found.Value.Spec, found.Value.TransitionTable, diagnostics);
    }

    /// <summary>单条流声明 → 骨架契约 + 链转移表（投影点；诊断经 <paramref name="diagnostics"/> 汇集）。</summary>
    private static Emitted Project(
        UsharpCompilation compilation, UsharpFlowDecl flow, ICollection<UsharpDiagnostic> diagnostics)
    {
        var nodes = UsharpNodePortReader.Read(compilation.Declarations);
        // 同文件节点表（D3）：步骤解析优先取本流所在文件的 [Node]，消除跨文件同名静默首胜。
        var sameFileNodes = UsharpNodePortReader.Read(compilation.Declarations, flow.SourceFile);
        var steps = BuildSteps(flow, nodes, sameFileNodes, diagnostics);

        var spec = new RoundSpec(flow.FlowId, steps)
        {
            Source = RoundSpecSource.Declared,
            SuccessCriterion = ParseSuccessCriterion(flow, diagnostics),
            RequiredPromptPorts = flow.RequiredPromptPorts,
            ViewId = flow.ViewId,
        };

        // R3 控制流：装配 [Branch]/[Switch]/[Call] 声明（缺省无声明 = 原样）；复用本处已读的 [Node] 端口表。
        spec = UsharpControlFlowEmitter.Apply(spec, compilation, nodes, diagnostics);

        return new Emitted(spec, UsharpStepSequence.ToTransitionTable(flow));
    }

    /// <summary>一次发射的中间产物（<see cref="UsharpEmit.Document"/> 的投影载体）。</summary>
    private sealed record Emitted(
        RoundSpec Spec,
        IReadOnlyDictionary<string, string> TransitionTable);

    /// <summary>
    /// <c>[Flow]</c> 步骤声明的可执行体装配（**唯一映射点**）：步骤键 → <c>[Node]</c> → <see cref="RoundStep"/>。
    /// 消费方：主流发射（<see cref="Emit"/>）与子流内联（<c>UsharpControlFlowEmitter.BuildChildSpec</c>）——禁各处再拼 <see cref="RoundStep"/>。
    /// </summary>
    /// <param name="flow">流声明（诊断归因来源）。</param>
    /// <param name="nodes">本编译的 <c>[Node]</c> 端口表（<see cref="UsharpNodePortReader.Read"/> 的产物）。</param>
    /// <param name="diagnostics">诊断出口（未映射步骤 ⇒ <c>US5002</c>；null ⇒ 静默跳过，供子流装配不计重复诊断）。</param>
    internal static List<RoundStep> BuildSteps(
        UsharpFlowDecl flow, IReadOnlyDictionary<string, UsharpNodeSpec> nodes,
        IReadOnlyDictionary<string, UsharpNodeSpec> sameFileNodes,
        ICollection<UsharpDiagnostic>? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(sameFileNodes);

        var steps = new List<RoundStep>(flow.Steps.Count);
        foreach (var step in flow.Steps)
        {
            // 同文件优先（消除跨文件同名静默首胜）；无同文件声明 ⇒ 回退全量（跨文件引用仍可用）。
            var node = UsharpNodeLookup.Resolve(step.Key, sameFileNodes, nodes);
            if (node is null)
            {
                diagnostics?.Add(UsharpDiagnostic.Error(UsharpCodes.FlowStepUnmapped,
                    $"[Flow] {flow.FlowId}: 步骤键 '{step.Key}' 无对应 [Node] 声明（无法解析 FuncName，可执行体未登记）",
                    flow.SourceFile, flow.LineNumber));
                continue;
            }
            steps.Add(CreateStep(step, node));
        }
        return steps;
    }

    /// <summary>单步装配（步骤键 = <c>[Node]</c> 名 = <see cref="RoundStep.NodeId"/>；<c>Emits</c>/<c>Kind</c>/执行体归属随声明透出）。</summary>
    private static RoundStep CreateStep(UsharpFlowStep step, UsharpNodeSpec node)
        => new(node.FuncName, node.InputPorts, node.OutputPorts, NodeId: step.Key)
        {
            Emits = step.Emits,
            Kind = node.Kind,
            Fn = node.DeclaredFn,
            Skill = node.Skill,
            Llm = node.Llm,
            Executor = node.Executor,
            NullablePorts = node.NullablePorts,
            ConditionalPorts = node.ConditionalPorts,
            InputSources = node.InputSources,
            // 上下文槽位（[Node] context= 原文）：随节点契约发布，Agent 内核绑定阶段解析/供给/编码。
            ContextSlots = node.ContextSlots,
            // 机读步骤契约（在 [Node] 声明面编译进 spec；执行器据此校验 required/outports 并驱动适配器）。
            RequiredPorts = node.RequiredPorts,
            ResultAdapter = node.ResultAdapter,
            DecisionAdapter = node.DecisionAdapter,
            ErrorMap = node.ErrorMap,
        };

    /// <summary>解析 <c>success=</c> 字段（<c>run_to_end</c> → RunToEnd；<c>decision</c>/缺省 → DecisionWord；未知值报 US5003 并回退 DecisionWord）。</summary>
    public static RoundSpecSuccessCriterion ParseSuccessCriterion(
        UsharpFlowDecl flow, ICollection<UsharpDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(flow);

        var value = flow.SuccessCriterion?.Trim();
        if (string.IsNullOrEmpty(value)) return RoundSpecSuccessCriterion.DecisionWord;
        if (string.Equals(value, "run_to_end", StringComparison.OrdinalIgnoreCase))
            return RoundSpecSuccessCriterion.RunToEnd;
        if (string.Equals(value, "decision", StringComparison.OrdinalIgnoreCase))
            return RoundSpecSuccessCriterion.DecisionWord;

        diagnostics?.Add(UsharpDiagnostic.Warn(UsharpCodes.SuccessCriterionUnknown,
            $"[Flow] {flow.FlowId}: 未知成功准则 success='{value}'（合法值：decision/run_to_end），按 decision 处理",
            flow.SourceFile, flow.LineNumber));
        return RoundSpecSuccessCriterion.DecisionWord;
    }
}
