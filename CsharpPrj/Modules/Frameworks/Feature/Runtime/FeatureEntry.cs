using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>功能状态（受控词，单源）：由事实/回执派生，禁手工填。</summary>
public static class FeatureStatus
{
    /// <summary>事实可读且存在可写 facet。</summary>
    public const string Ready = "ready";

    /// <summary>事实为空（无功能/facet）。</summary>
    public const string Empty = "empty";

    /// <summary>全部 facet 只读。</summary>
    public const string Readonly = "readonly";

    /// <summary>最近一次提交被拒/部分完成。</summary>
    public const string Fault = "fault";

    /// <summary>目录条目缺必填项（不可寻址）。</summary>
    public const string Incomplete = "incomplete";

    /// <summary>是否受控状态词。</summary>
    public static bool IsControlled(string? status)
        => status is Ready or Empty or Readonly or Fault or Incomplete;
}

/// <summary>
/// 顶层功能目录条目（一个顶层使用功能 = 一条）：Id / 声明 / 事实源 / Handler / 状态 / 最近回执。
/// <para>判据载体 = 字段非空与受控状态词，非执行者叙述。</para>
/// </summary>
public sealed record FeatureEntry(
    string FeatureId,
    string Kind,
    string Label,
    string Owner,
    string DeclarationRef,
    string FactsSourceId,
    IReadOnlyList<string> HandlerIds,
    string Status,
    int Revision,
    FeatureReceipt? LastReceipt = null)
{
    /// <summary>
    /// 条目合格：必填项齐备 ∧ 状态受控 ∧（存在可写 facet 时至少一个 handler）。
    /// <para><paramref name="writableFacetCount"/> 由声明面复算（0 ⇒ 无写回义务）。</para>
    /// </summary>
    public bool IsWellFormed(int writableFacetCount, out string? reason)
    {
        if (string.IsNullOrWhiteSpace(FeatureId)) { reason = FeatureCodes.CatalogEntryIncomplete + ":feature-id"; return false; }
        if (string.IsNullOrWhiteSpace(Kind)) { reason = FeatureCodes.CatalogEntryIncomplete + ":kind"; return false; }
        if (string.IsNullOrWhiteSpace(Label)) { reason = FeatureCodes.CatalogEntryIncomplete + ":label"; return false; }
        if (string.IsNullOrWhiteSpace(Owner)) { reason = FeatureCodes.CatalogEntryIncomplete + ":owner"; return false; }
        if (string.IsNullOrWhiteSpace(DeclarationRef)) { reason = FeatureCodes.CatalogEntryIncomplete + ":declaration"; return false; }
        if (string.IsNullOrWhiteSpace(FactsSourceId)) { reason = FeatureCodes.CatalogEntryIncomplete + ":facts-source"; return false; }
        if (!FeatureStatus.IsControlled(Status)) { reason = FeatureCodes.CatalogEntryIncomplete + ":status"; return false; }
        if (Status == FeatureStatus.Incomplete) { reason = FeatureCodes.CatalogEntryIncomplete + ":" + FeatureId; return false; }
        if (writableFacetCount > 0 && HandlerIds.Count == 0)
        {
            reason = FeatureCodes.CatalogEntryIncomplete + ":handler";
            return false;
        }

        reason = null;
        return true;
    }
}
