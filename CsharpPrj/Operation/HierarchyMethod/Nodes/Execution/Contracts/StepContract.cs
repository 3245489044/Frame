using System;
using System.Collections.Generic;
using System.Linq;
using Operation.HierarchyMethod.Nodes.Workflows;

namespace Operation.HierarchyMethod.Nodes.Execution;

/// <summary>
/// 步骤契约违规（统一载荷）：`node` + 缺失键 + 实际产出（或注入）键。
/// <para>框架只强制「集合关系」（required ⊆ 注入 / outports ⊆ 产出），不规定键名语义；
/// 违规不在函数内各自抛码，由执行器统一收集、轮末一次性报告。</para>
/// </summary>
public sealed record ContractViolation(
    string Node,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Produced)
{
    /// <summary>绑定前违规：缺失 = 必填端口，produced 位承载「实际注入键」（结构事实）。</summary>
    public static ContractViolation Required(string node, IReadOnlyList<string> missing, IReadOnlyList<string> injected)
        => new(node, missing, injected);
}

/// <summary>步骤执行归一三态（resultAdapter 产物；与函数返回形态解耦）。</summary>
public enum StepOutcomeKind
{
    Produced,
    Skipped,
    Failed,
}

/// <summary>步骤执行归一结果：函数返回值经 resultAdapter 收敛后的唯一形态。</summary>
public sealed record StepResult(
    StepOutcomeKind Kind,
    IReadOnlyDictionary<string, object?> Ports,
    RoundFailure? Failure = null,
    string? Decision = null)
{
    public static IReadOnlyDictionary<string, object?> EmptyPorts { get; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    public static StepResult Of(IReadOnlyDictionary<string, object?> ports) => new(StepOutcomeKind.Produced, ports);
    public static StepResult Skipped() => new(StepOutcomeKind.Skipped, EmptyPorts);
    public static StepResult Failed(RoundFailure failure) => new(StepOutcomeKind.Failed, EmptyPorts, failure);
}

/// <summary>步骤决策词表（decisionAdapter 产物）：框架只认 stop/continue/error 三值，具体词表由适配器承担。</summary>
public enum StepDecision
{
    Stop,
    Continue,
    Error,
}

/// <summary>
/// 机读步骤契约（<c>[Node]</c>/<c>[Round]</c> 声明编译产物）：入/出/必填 + 结果/决策适配器 + 错误映射。
/// <para>端口名与提示词语义属各域声明，框架只消费集合关系；适配器名是域词表到框架词表的唯一转换点。</para>
/// </summary>
public sealed record StepContract(
    string Node,
    IReadOnlyList<string> InPorts,
    IReadOnlyList<string> OutPorts,
    IReadOnlyList<string> Required,
    string? ResultAdapter,
    string? DecisionAdapter,
    IReadOnlyDictionary<string, string> ErrorMap,
    IReadOnlyCollection<string> NullablePorts,
    IReadOnlyCollection<string> ConditionalPorts)
{
    /// <summary>从声明步骤编译契约（唯一构造点）。</summary>
    public static StepContract From(RoundStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return new StepContract(
            step.EffectiveNodeId,
            step.ParameterKeys,
            step.ResultKeys,
            step.RequiredPorts,
            step.ResultAdapter,
            step.DecisionAdapter,
            step.ErrorMap,
            step.EffectiveNullablePorts,
            step.EffectiveConditionalPorts);
    }

    /// <summary>绑定前校验：必填端口必须实际注入且非空白（required ⊆ 实际注入）。空 = 闭合。</summary>
    public IReadOnlyList<string> MissingRequired(IReadOnlyDictionary<string, object?> injected)
    {
        ArgumentNullException.ThrowIfNull(injected);

        var missing = new List<string>();
        foreach (var port in Required)
        {
            if (string.IsNullOrWhiteSpace(port)) continue;
            if (!injected.TryGetValue(port, out var value) || IsBlank(value))
                missing.Add(port);
        }
        return missing;
    }

    /// <summary>绑定后校验：声明产出端口必须实际产出（outports ⊆ 产出键，豁免 nullable/conditional）。空 = 闭合。</summary>
    public IReadOnlyList<string> MissingOutPorts(IReadOnlyDictionary<string, object?> produced)
    {
        ArgumentNullException.ThrowIfNull(produced);

        var missing = new List<string>();
        foreach (var port in OutPorts)
        {
            if (string.IsNullOrWhiteSpace(port)) continue;
            if (ConditionalPorts.Contains(port, StringComparer.Ordinal)) continue;

            if (!produced.TryGetValue(port, out var value)) { missing.Add(port); continue; }
            if (value is null && !NullablePorts.Contains(port, StringComparer.Ordinal)) missing.Add(port);
        }
        return missing;
    }

    private static bool IsBlank(object? value)
        => value is null || (value is string text && string.IsNullOrWhiteSpace(text));
}

/// <summary>
/// 契约适配器注册表（框架侧扩展点）：
/// 结果适配器把函数返回值/端口归一成 <see cref="StepResult"/>；
/// 决策适配器把域词表映射成 <see cref="StepDecision"/>（如 rule_match 的 stop/continue 与 verify_handoff 的 ⊥/fail 各留各表）。
/// </summary>
public static class StepContractAdapters
{
    private static readonly Dictionary<string, Func<RoundStep, IReadOnlyDictionary<string, object?>, NodeRoundContext, bool>>
        ResultAdapters = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Func<string?, StepDecision>>
        DecisionAdapters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>注册结果适配器（幂等：同名后注册覆盖，允许领域侧最终裁定）。</summary>
    public static void RegisterResult(
        string name,
        Func<RoundStep, IReadOnlyDictionary<string, object?>, NodeRoundContext, bool> apply)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("适配器名不得为空", nameof(name));
        ArgumentNullException.ThrowIfNull(apply);
        ResultAdapters[name] = apply;
    }

    /// <summary>注册决策适配器（幂等：同名后注册覆盖）。</summary>
    public static void RegisterDecision(string name, Func<string?, StepDecision> map)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("适配器名不得为空", nameof(name));
        ArgumentNullException.ThrowIfNull(map);
        DecisionAdapters[name] = map;
    }

    /// <summary>应用声明的结果适配器；未声明/未注册 ⇒ false（调用方回退既有三态结果，零回归）。</summary>
    public static bool TryApplyResult(
        string? name, RoundStep step, IReadOnlyDictionary<string, object?> ports, NodeRoundContext ctx)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (!ResultAdapters.TryGetValue(name!, out var apply)) return false;
        return apply(step, ports, ctx);
    }

    /// <summary>映射声明决策适配器；未声明/未注册 ⇒ null（调用方不产出归一决策）。</summary>
    public static StepDecision? TryMapDecision(string? name, string? decisionWord)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return DecisionAdapters.TryGetValue(name!, out var map) ? map(decisionWord) : null;
    }
}
