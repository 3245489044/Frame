using System;
using System.Collections.Generic;
using UniversalWorkflowFramework.Relations;
using UniversalWorkflowFramework.StorageFramework.Batch;
using UniversalWorkflowFramework.StorageFramework.Delete;

namespace Operation.DataStoreDriven.Entities;

/// <summary>
/// 清理结论（删除流水线的结构投影）：把 <see cref="DeleteItemOutcome"/> 的文本原因
/// 分离成「状态 + 各面事实 + 重建阻断」三段，判据不再依赖 <c>StartsWith("Ok")</c> 一类文本猜测。
/// </summary>
/// <param name="RequestedKey">请求键。</param>
/// <param name="CarrierKey">实际命中载体键（未命中 ⇒ null）。</param>
/// <param name="Status">删除流水线状态词（单源 = <see cref="BatchItemStatus"/>）。</param>
/// <param name="RowAfter">删后行面事实（读己之写）。</param>
/// <param name="EndpointAfter">删后图端点面事实。</param>
/// <param name="EdgesAfter">删后边面事实（未观测 ⇒ NotApplicable）。</param>
/// <param name="Completion">完成证据（成功项必有）。</param>
/// <param name="PendingRebuildBlockers">重建阻断项（非空 ⇒ 不得重建同键实体）。</param>
/// <param name="ReasonCode">结构原因码（成功 ⇒ null）。</param>
public sealed record EntityPurgeFacts(
    string RequestedKey,
    string? CarrierKey,
    BatchItemStatus Status,
    EntityFace RowAfter,
    EntityFace EndpointAfter,
    EntityFace EdgesAfter,
    DeleteCompletion? Completion,
    IReadOnlyList<string> PendingRebuildBlockers,
    string? ReasonCode)
{
    /// <summary>删除是否成立：回执态成立 ∧ 行面事实成立（行已消失/不适用 ∨ 版本前进）。</summary>
    /// <para>禁只看回执状态：<c>Skipped/Ok</c> 与「实体仍在且版本未前进」同时出现时，删除不成立。</para>
    public bool Ok => Status is BatchItemStatus.Ok or BatchItemStatus.Skipped
        && (RowAfter.State is EntityFaceState.Missing or EntityFaceState.NotApplicable
            || Completion?.Kind == DeleteCompletionKind.RevisionAdvanced);

    /// <summary>是否允许重建同键实体（判据 = 阻断项为空，不是删除状态）。</summary>
    public bool RebuildAllowed => PendingRebuildBlockers.Count == 0;

    /// <summary>删除流水线结果 → 清理结论（各面事实由调用方复读给出）。</summary>
    public static EntityPurgeFacts From(
        DeleteItemOutcome item,
        EntityFace rowAfter,
        EntityFace endpointAfter,
        EntityFace? edgesAfter = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new EntityPurgeFacts(
            item.RequestedKey,
            item.ResolvedKey,
            item.Status,
            rowAfter,
            endpointAfter,
            edgesAfter ?? EntityFace.NotApplicable("graph-not-observed"),
            item.Completion,
            item.PendingRebuildBlockers,
            item.Message);
    }

    /// <summary>未声明清理面（域无删除配方）：不是失败，也不是「已删除」。</summary>
    public static EntityPurgeFacts NotApplicable(string key, string reasonCode) => new(
        key, null, BatchItemStatus.Skipped,
        EntityFace.NotApplicable(reasonCode), EntityFace.NotApplicable(reasonCode), EntityFace.NotApplicable(reasonCode),
        null, Array.Empty<string>(), reasonCode);

    /// <summary>清理不可执行（未注册域 / 删除流水线未装配）：显式拒绝，禁静默半删。</summary>
    public static EntityPurgeFacts Rejected(string key, string reasonCode) => new(
        key, null, BatchItemStatus.Rejected,
        EntityFace.Unobservable(reasonCode), EntityFace.Unobservable(reasonCode), EntityFace.Unobservable(reasonCode),
        null, Array.Empty<string>(), reasonCode);
}
