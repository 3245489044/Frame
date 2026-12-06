using System;
using System.Collections.Generic;
using System.Linq;
using UniversalWorkflowFramework.StorageFramework.Batch;

namespace UniversalWorkflowFramework.StorageFramework.Delete;

/// <summary>删除模式：<c>Auto</c> = 按 recipe 声明执行（含级联）；<c>Direct</c> = 只删主载体（禁级联）。</summary>
public enum DeleteMode
{
    Auto = 0,
    Cascade = 1,
    Direct = 2,
}

/// <summary>
/// 删除请求（域无关）：域 + 请求键集 + 意图/执行者（供守卫使用）。
/// <para>域键归一由 recipe 负责（<see cref="IDeleteRecipe.ResolveKeys"/>），调用方不做字符串猜域。</para>
/// </summary>
public sealed record DeleteRequest(
    string Domain,
    IReadOnlyList<string> Keys,
    string Intent = "user_requested",
    string Actor = "ui",
    DeleteMode Mode = DeleteMode.Auto)
{
    /// <summary>请求键集（null ⇒ 空集，禁 NRE）。</summary>
    public IReadOnlyList<string> SafeKeys => Keys ?? Array.Empty<string>();
}

/// <summary>删除完成证据种类（二值完成判据 + 两类拒绝；不可由 bool / 数值反推）。</summary>
public enum DeleteCompletionKind
{
    /// <summary>删除后探针不存在（物理删除；不要求版本前进）。</summary>
    AbsentAfterDelete = 0,

    /// <summary>行仍存在但版本前进（逻辑删除/墓碑）。</summary>
    RevisionAdvanced,

    /// <summary>请求被拒绝（守卫/键不可解析/级联失败）。</summary>
    Rejected,

    /// <summary>已执行但完成不能成立（revision-unsupported / revision-not-advanced / 探针-删除不一致）。</summary>
    NotApplied,
}

/// <summary>完成证据（唯一完成模型）：种类 + 可复算原因码 + 前后版本。</summary>
public sealed record DeleteCompletion(
    DeleteCompletionKind Kind, string? ReasonCode = null, long Before = 0, long After = 0)
{
    /// <summary>完成成立（AbsentAfterDelete ∨ RevisionAdvanced）。</summary>
    public bool IsComplete => Kind is DeleteCompletionKind.AbsentAfterDelete or DeleteCompletionKind.RevisionAdvanced;
}

/// <summary>
/// 逐项删除结果（结构事实）：请求键 / 实际命中载体键 / 状态 / 探针结论 / 已执行级联 / 可见化原因。
/// <para>状态词表唯一来源 = <see cref="BatchItemStatus"/>；禁自造「视为已删除」等叙述替代状态。</para>
/// <para><see cref="Completion"/> = 完成证据的唯一载体；仅在已达成判定（成功 / 探针核对）时非空，
/// 未核对路径保持 null（不伪造证据）。</para>
/// </summary>
public sealed record DeleteItemOutcome(
    string RequestedKey,
    string? ResolvedKey,
    BatchItemStatus Status,
    string? Probe,
    IReadOnlyList<string> Cascades,
    string? Message)
{
    /// <summary>完成证据（成功项必有；拒绝/未应用项给出原因码）。</summary>
    public DeleteCompletion? Completion { get; init; }

    /// <summary>
    /// 重建前置阻断项（双轴语义）：级联声明 <c>MustCompleteBeforeRebuild</c> 但未生效时登记于此。
    /// 语义 = **删除本身成立**（不抬成 Rejected），但**不得重建同键实体**；空集 = 可重建。
    /// </summary>
    public IReadOnlyList<string> PendingRebuildBlockers { get; init; } = Array.Empty<string>();

    /// <summary>是否允许重建同键实体（重建判据 = 该属性，不是删除状态）。</summary>
    public bool RebuildAllowed => PendingRebuildBlockers.Count == 0;

    /// <summary>是否成功（含幂等跳过）。</summary>
    public bool IsOk => Status is BatchItemStatus.Ok or BatchItemStatus.Skipped;

    /// <summary>按状态建结果（级联清单缺省为空）。</summary>
    public static DeleteItemOutcome Of(
        string key, string? resolvedKey, BatchItemStatus status, string? message,
        string? probe = null, IReadOnlyList<string>? cascades = null)
        => new(key, resolvedKey, status, probe, cascades ?? Array.Empty<string>(), message);

    /// <summary>成功项。</summary>
    public static DeleteItemOutcome Ok(string key, string? resolvedKey, string? probe = null,
        IReadOnlyList<string>? cascades = null, string? message = null)
        => Of(key, resolvedKey, BatchItemStatus.Ok, message, probe, cascades);

    /// <summary>幂等跳过（唯一合法前提：verify 已确认载体不存在）。</summary>
    public static DeleteItemOutcome Skipped(string key, string? probe, string message)
        => Of(key, null, BatchItemStatus.Skipped, message, probe);

    /// <summary>拒绝项（键不可解析 / 守卫拒绝 / 探针-删除不一致 / 级联失败 / verify 未通过）。</summary>
    public static DeleteItemOutcome Rejected(string key, string message, string? resolvedKey = null,
        string? probe = null, IReadOnlyList<string>? cascades = null)
        => Of(key, resolvedKey, BatchItemStatus.Rejected, message, probe, cascades);

    /// <summary>删除载体返回「不存在」时的显式结果。</summary>
    public static DeleteItemOutcome NotFound(string key, string message, string? resolvedKey = null,
        string? probe = null)
        => Of(key, resolvedKey, BatchItemStatus.NotFound, message, probe);
}

/// <summary>整批删除结果（逐项清单；禁整批静默）。</summary>
public sealed record DeleteReceipt(IReadOnlyList<DeleteItemOutcome> Items)
{
    /// <summary>成功项数（含幂等跳过）。</summary>
    public int OkCount => Items.Count(i => i.IsOk);

    /// <summary>失败项数。</summary>
    public int FailCount => Items.Count - OkCount;

    /// <summary>是否全部成功。</summary>
    public bool AllOk => FailCount == 0;

    /// <summary>空结果。</summary>
    public static DeleteReceipt Empty { get; } = new(Array.Empty<DeleteItemOutcome>());
}
