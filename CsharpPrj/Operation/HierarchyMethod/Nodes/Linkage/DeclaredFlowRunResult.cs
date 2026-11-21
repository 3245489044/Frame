using System;
using System.Collections.Generic;
using Operation.HierarchyMethod.Nodes;

namespace Operation.HierarchyMethod.Nodes.Linkage;

/// <summary>
/// 声明流运行结果（**框架镜像**）—— 把「已声明的一条 [Flow] 跑一次」的结论面与 Agent 侧工作流结果类型解耦，
/// 使 Frame 通用执行器无需反向依赖应用层程序集（G-3 单向依赖）。
/// <para>
/// <see cref="Outputs"/> 为**读投影类流**（S4-a）的产物回收面：簿记流（写侧）只需结论 ⇒ 恒 null，零改动；
/// 读投影流（如 <c>context-projection</c>）需把节点产物交回调用方 ⇒ 由执行器自 <c>NodeRoundResult.Records</c> 收割。
/// </para>
/// </summary>
/// <param name="Ok">是否成功。</param>
/// <param name="Error">失败归因（Ok=true 时为空）。</param>
/// <param name="ErrorStep">失败步骤（诊断可见化用）。</param>
/// <param name="ErrorClass">失败类别（诊断可见化用）。</param>
public readonly record struct DeclaredFlowRunResult(bool Ok, string? Error, string? ErrorStep, string? ErrorClass)
{
    /// <summary>本轮节点执行记录（读投影流回收产物用；簿记流 / 失败 ⇒ null）。</summary>
    public IReadOnlyList<NodeExecutionRecord>? Outputs { get; init; }

    /// <summary>实际执行的步骤集（F4 投影审计；未投影 / 不可用 ⇒ null）。</summary>
    public IReadOnlyList<string>? ExecutedSteps { get; init; }

    /// <summary>失败受控码（如 <c>exec.port-missing</c> / <c>round.identity-missing</c>；成功 / 未归因 ⇒ null）。</summary>
    public string? ErrorCode { get; init; }

    /// <summary>成功结论。</summary>
    public static DeclaredFlowRunResult Committed() => new(true, null, null, null);

    /// <summary>成功结论 + 产物回收（读投影类流）。</summary>
    /// <param name="outputs">本轮节点执行记录。</param>
    public static DeclaredFlowRunResult Committed(IReadOnlyList<NodeExecutionRecord>? outputs)
        => new(true, null, null, null) { Outputs = outputs };

    /// <summary>成功结论 + 产物回收 + 实执行步骤集（F4）。</summary>
    public static DeclaredFlowRunResult Committed(
        IReadOnlyList<NodeExecutionRecord>? outputs, IReadOnlyList<string>? executedSteps)
        => new(true, null, null, null) { Outputs = outputs, ExecutedSteps = executedSteps };

    /// <summary>失败结论（归因逐字携带，供诊断可见化）；<paramref name="errorCode"/> 为失败受控码（可空）。</summary>
    public static DeclaredFlowRunResult Failed(string? error, string? errorStep, string? errorClass, string? errorCode = null)
        => new(false, error, errorStep, errorClass) { ErrorCode = errorCode };

    /// <summary>
    /// 未齐备结论（P2a 三态之一）：声明面要求的上下文未提供 ⇒ <see cref="ErrorClass"/> 固定为
    /// <see cref="MissingErrorClass"/>，调用方须映射为可见化的 Missing（**不得降级为 Failed**）。
    /// </summary>
    /// <param name="error">归因正文（缺哪些键）。</param>
    /// <param name="errorCode">受控码（如 <c>flow-view-unwired:&lt;view&gt;</c>）。</param>
    public static DeclaredFlowRunResult Missing(string? error, string? errorCode = null)
        => new(false, error, null, MissingErrorClass) { ErrorCode = errorCode };

    /// <summary>未齐备结论的类别标记（判据载体：结论三态可见，禁与执行失败混同）。</summary>
    public const string MissingErrorClass = "missing";

    /// <summary>是否未齐备（诊断/映射判据）。</summary>
    public bool IsMissing
        => !Ok && string.Equals(ErrorClass, MissingErrorClass, StringComparison.Ordinal);
}
