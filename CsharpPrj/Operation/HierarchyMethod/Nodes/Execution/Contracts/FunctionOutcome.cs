using System;
using System.Collections.Generic;

namespace Operation.HierarchyMethod.Nodes.Execution;

/// <summary>函数结果三态（治「空结果即缺端口」）：Produced 才进入端口判定；Failed 带码；Skipped 登记为合法跳过。</summary>
public enum FunctionOutcomeKind
{
    Produced,
    Failed,
    Skipped,
}

/// <summary>
/// 领域拒绝的结构事实（单失败面）：拒绝是业务结论，不是「实现少返回了端口」。
/// <para>判据载体 = code/key/expected/actual 四元组（结构事实），消费方据此可见化，不再解析自由文本。</para>
/// </summary>
public sealed record StepRejection(
    string Code,
    string Key,
    string Expected,
    string Actual);

/// <summary>
/// 步骤端口结果（单失败面）：声明出参始终完整（缺值 null），拒绝另立 <see cref="Rejection"/>。
/// <para>约定：<see cref="Rejection"/> 非空 ⇒ <see cref="Ports"/> 必须覆盖全部声明出参；
/// 「实现缺陷」才走 <c>exec.port-missing</c>，领域拒绝走 <c>exec.domain-rejected</c>。</para>
/// </summary>
public sealed record StepPortResult(
    IReadOnlyDictionary<string, object?> Ports,
    StepRejection? Rejection,
    string? ErrorPort = null);

/// <summary>函数结果三态记录：<see cref="Failure"/> 在 <see cref="FunctionOutcomeKind.Failed"/> 时必填。</summary>
public sealed record FunctionOutcome(
    FunctionOutcomeKind Kind,
    IReadOnlyDictionary<string, object?> Ports,
    RoundFailure? Failure = null)
{
    /// <summary>步骤级契约结论（事实上报；动作由轮级 Apply 统一裁决，本层不 throw）。</summary>
    public RoundContractVerdict? ContractVerdict { get; init; }

    /// <summary>领域拒绝（结构事实；非空时端口缺失判定让位，失败归因改走 <c>exec.domain-rejected</c>）。</summary>
    public StepRejection? Rejection { get; init; }

    public static FunctionOutcome Of(IReadOnlyDictionary<string, object?> ports)
        => new(FunctionOutcomeKind.Produced, ports);

    /// <summary>领域拒绝结果：端口保留（声明出参全在），拒绝随结果上浮。</summary>
    public static FunctionOutcome Rejected(IReadOnlyDictionary<string, object?> ports, StepRejection rejection)
        => new(FunctionOutcomeKind.Produced, ports) { Rejection = rejection };

    public static FunctionOutcome Failed(RoundFailure failure)
        => new(FunctionOutcomeKind.Failed, new Dictionary<string, object?>(StringComparer.Ordinal), failure);

    public static FunctionOutcome Skipped()
        => new(FunctionOutcomeKind.Skipped, new Dictionary<string, object?>(StringComparer.Ordinal));
}
