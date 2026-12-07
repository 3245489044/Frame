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

/// <summary>级联取证项：声明名 + 实际影响行数（0 = 未生效/未知）。</summary>
public readonly record struct CascadeEvidence(string Name, int Affected);

/// <summary>
/// 逐项删除结果（结构事实）：请求键 / 实际命中载体键 / 状态 / 探针结论 / 已执行级联 / 可见化原因。
/// <para>状态词表唯一来源 = <see cref="BatchItemStatus"/>；禁自造「视为已删除」等叙述替代状态。</para>
/// <para><see cref="Completion"/> = 完成证据的唯一载体（类型在 UniversalWorkflowFramework 共享内核）；
/// 仅在已达成判定（成功 / 探针核对）时非空，未核对路径保持 null（不伪造证据）。</para>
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

    /// <summary>
    /// 级联取证（声明名 → 实际影响行数）：<c>Affected=0</c> 表示声明了但零生效。
    /// <para>与 <see cref="Cascades"/> 正交：Cascades = 已生效名单；本项 = 生效规模（供回执判读与部分清理识别）。</para>
    /// </summary>
    public IReadOnlyList<CascadeEvidence> CascadeEvidence { get; init; } = Array.Empty<CascadeEvidence>();

    /// <summary>级联影响总行数（0 = 声明但零生效）。</summary>
    public int CascadeAffected
    {
        get
        {
            var total = 0;
            foreach (var evidence in CascadeEvidence) total += evidence.Affected;
            return total;
        }
    }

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

    /// <summary>不可判定项数（Unknown ≠ 失败；必须与失败分开计数）。</summary>
    public int UnknownCount => Items.Count(i => i.Status == BatchItemStatus.Unknown);

    /// <summary>失败项数（只计拒绝/冲突；不可判定不压成失败）。</summary>
    public int FailCount => Items.Count(i => i.Status is BatchItemStatus.Rejected or BatchItemStatus.Conflict);

    /// <summary>是否全部成功（空批视为成功；Unknown 不算成功）。</summary>
    public bool AllOk => Items.Count == 0 || Items.All(i => i.IsOk);

    /// <summary>空结果。</summary>
    public static DeleteReceipt Empty { get; } = new(Array.Empty<DeleteItemOutcome>());
}