using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>facet 形态（封闭三值）：文本 / 选择 / 只读派生。</summary>
public enum FeatureFacetKind
{
    /// <summary>可写或只读文本，正文进入 <see cref="FeatureDocument.Text"/>。</summary>
    Text = 0,

    /// <summary>候选集选择，键进入 <see cref="FeatureDocument.Selections"/> 侧车。</summary>
    Selection = 1,

    /// <summary>只读派生值（无正文、无选择），必须携带 <c>ReadonlyReason</c>。</summary>
    Derived = 2,
}

/// <summary>选择基数（受控词）：单值 / 多值。</summary>
public enum SelectionCardinality
{
    /// <summary>至多一个键。</summary>
    Single = 0,

    /// <summary>零到多个键（排序稳定、去重）。</summary>
    Multiple = 1,
}

/// <summary>
/// 引用值（一等值）：可点锚点载体。<see cref="Kind"/> 是不透明标签（域词只在事实源/渲染宿主），
/// <see cref="Key"/> 是目标实体键，<see cref="Label"/> 是显示文本（空 ⇒ 用 Key）。
/// </summary>
public sealed record FeatureRelationRef(string Kind, string Key, string Label);

/// <summary>文本 facet 规格。</summary>
/// <param name="Text">正文（原文逐行；LF 归一由 Compose 承担）。</param>
/// <param name="Editable">是否可写；false ⇒ 父级 facet 必须给 <c>ReadonlyReason</c>。</param>
/// <param name="Target">写目标；可写时为必填。</param>
public sealed record FeatureTextFacet(string Text, bool Editable, FeatureTarget? Target);

/// <summary>选择 facet 规格（候选与写回由 <see cref="ISelectionSource"/> 承担）。</summary>
public sealed record FeatureSelectionFacet(
    string SourceId,
    string Scope,
    string Slot,
    SelectionCardinality Cardinality,
    IReadOnlyList<string> SelectedKeys);

/// <summary>
/// facet 规格：三态恰居其一 —— <see cref="Text"/> 非空、<see cref="Selection"/> 非空、
/// 或 <see cref="Derived"/>（两者皆空且 <see cref="ReadonlyReason"/> 非空）。
/// </summary>
public sealed record FeatureFacet(
    string FacetId,
    string Label,
    FeatureFacetKind FacetKind,
    FeatureTextFacet? Text,
    FeatureSelectionFacet? Selection,
    string? ReadonlyReason)
{
    /// <summary>
    /// 引用锚点（只由事实源填充；内核不解释 <see cref="FeatureRelationRef.Kind"/> 语义）。
    /// <para>渲染侧编码为 <c>data-ref-*</c>；空 = 无锚点。</para>
    /// </summary>
    public IReadOnlyList<FeatureRelationRef>? Refs { get; init; }

    /// <summary>形态合法：三态恰居其一（<c>FacetAmbiguous</c> 的唯一判据）。</summary>
    public bool IsWellFormed(out string? reason)
    {
        if (string.IsNullOrWhiteSpace(FacetId))
        {
            reason = FeatureCodes.FacetAmbiguous + ":empty-id";
            return false;
        }

        switch (FacetKind)
        {
            case FeatureFacetKind.Text:
                if (Text is null || Selection is not null)
                {
                    reason = FeatureCodes.FacetAmbiguous + ":" + FacetId + ":text";
                    return false;
                }

                if (Text.Editable && Text.Target is null)
                {
                    reason = FeatureCodes.TextTargetMissing + ":" + FacetId;
                    return false;
                }

                if (!Text.Editable && string.IsNullOrWhiteSpace(ReadonlyReason))
                {
                    reason = FeatureCodes.FacetAmbiguous + ":" + FacetId + ":readonly-reason";
                    return false;
                }

                reason = null;
                return true;

            case FeatureFacetKind.Selection:
                if (Selection is null || Text is not null)
                {
                    reason = FeatureCodes.FacetAmbiguous + ":" + FacetId + ":selection";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(Selection.SourceId)
                    || string.IsNullOrWhiteSpace(Selection.Scope)
                    || string.IsNullOrWhiteSpace(Selection.Slot))
                {
                    reason = FeatureCodes.SelectionSourceMissing + ":" + FacetId;
                    return false;
                }

                if (Selection.Cardinality == SelectionCardinality.Single && Selection.SelectedKeys.Count > 1)
                {
                    reason = FeatureCodes.SelectionCardinalityViolated + ":" + FacetId;
                    return false;
                }

                reason = null;
                return true;

            case FeatureFacetKind.Derived:
                if (Text is not null || Selection is not null)
                {
                    reason = FeatureCodes.FacetAmbiguous + ":" + FacetId + ":derived";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(ReadonlyReason))
                {
                    reason = FeatureCodes.FacetAmbiguous + ":" + FacetId + ":derived-reason";
                    return false;
                }

                reason = null;
                return true;

            default:
                reason = FeatureCodes.FacetAmbiguous + ":" + FacetId + ":kind";
                return false;
        }
    }
}
