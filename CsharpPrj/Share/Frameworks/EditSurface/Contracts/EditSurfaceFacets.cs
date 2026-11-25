using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>facet 形态（封闭三值）：文本 / 选择 / 只读派生。</summary>
public enum EditFacetKind
{
    /// <summary>可写或只读文本，正文进入 <see cref="EditSurfaceDocument.Text"/>。</summary>
    Text = 0,

    /// <summary>候选集选择，键进入 <see cref="EditSurfaceDocument.Selections"/> 侧车。</summary>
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
/// 唯一写目标（不透明）：<c>Domain</c> + <c>Key</c>（+ 可选 <c>Field</c>）。
/// <para>Frame 只搬运，不解释域语义（域分派在 handler/provider）。</para>
/// </summary>
public sealed record EditTarget(string Domain, string Key, string? Field = null)
{
    /// <summary>规范形态：<c>domain:key</c> 或 <c>domain:key#field</c>。</summary>
    public override string ToString()
        => string.IsNullOrWhiteSpace(Field) ? Domain + ":" + Key : Domain + ":" + Key + "#" + Field;

    /// <summary>解析规范形态；空/非法 ⇒ null（调用方决定 fault，禁静默造目标）。</summary>
    public static EditTarget? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var text = value!.Trim();
        var hash = text.IndexOf('#');
        var field = hash >= 0 ? text[(hash + 1)..] : null;
        var head = hash >= 0 ? text[..hash] : text;

        var colon = head.IndexOf(':');
        if (colon <= 0 || colon == head.Length - 1) return null;

        var domain = head[..colon];
        var key = head[(colon + 1)..];
        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(key)) return null;

        return new EditTarget(domain, key, string.IsNullOrWhiteSpace(field) ? null : field);
    }
}

/// <summary>实体引用（不透明）：Frame 不解释 <c>Kind</c> 语义（节点/轮次等只在 facts source）。</summary>
public sealed record EditSubject(string Kind, string Identity);

/// <summary>文本 facet 规格。</summary>
/// <param name="Text">正文（原文逐行；LF 归一由 Compose 承担）。</param>
/// <param name="Editable">是否可写；false ⇒ 父级 facet 必须给 <c>ReadonlyReason</c>。</param>
/// <param name="Target">写目标；可写时为必填。</param>
public sealed record TextFacetSpec(string Text, bool Editable, EditTarget? Target);

/// <summary>选择 facet 规格（候选与写回由 <see cref="ITextSelectionSource"/> 承担）。</summary>
public sealed record SelectionFacetSpec(
    string SourceId,
    string Scope,
    string Slot,
    SelectionCardinality Cardinality,
    IReadOnlyList<string> SelectedKeys);

/// <summary>
/// facet 规格：三态恰居其一 —— <see cref="Text"/> 非空、<see cref="Selection"/> 非空、
/// 或 <see cref="Derived"/>（两者皆空且 <see cref="ReadonlyReason"/> 非空）。
/// </summary>
public sealed record EditFacetSpec(
    string FacetId,
    string Label,
    EditFacetKind FacetKind,
    TextFacetSpec? Text,
    SelectionFacetSpec? Selection,
    string? ReadonlyReason)
{
    /// <summary>形态合法：三态恰居其一（<c>FacetAmbiguous</c> 的唯一判据）。</summary>
    public bool IsWellFormed(out string? reason)
    {
        if (string.IsNullOrWhiteSpace(FacetId))
        {
            reason = EditSurfaceCodes.FacetAmbiguous + ":empty-id";
            return false;
        }

        switch (FacetKind)
        {
            case EditFacetKind.Text:
                if (Text is null || Selection is not null)
                {
                    reason = EditSurfaceCodes.FacetAmbiguous + ":" + FacetId + ":text";
                    return false;
                }

                if (Text.Editable && Text.Target is null)
                {
                    reason = EditSurfaceCodes.TextTargetMissing + ":" + FacetId;
                    return false;
                }

                if (!Text.Editable && string.IsNullOrWhiteSpace(ReadonlyReason))
                {
                    reason = EditSurfaceCodes.FacetAmbiguous + ":" + FacetId + ":readonly-reason";
                    return false;
                }

                reason = null;
                return true;

            case EditFacetKind.Selection:
                if (Selection is null || Text is not null)
                {
                    reason = EditSurfaceCodes.FacetAmbiguous + ":" + FacetId + ":selection";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(Selection.SourceId)
                    || string.IsNullOrWhiteSpace(Selection.Scope)
                    || string.IsNullOrWhiteSpace(Selection.Slot))
                {
                    reason = EditSurfaceCodes.SelectionSourceMissing + ":" + FacetId;
                    return false;
                }

                if (Selection.Cardinality == SelectionCardinality.Single && Selection.SelectedKeys.Count > 1)
                {
                    reason = EditSurfaceCodes.SelectionCardinalityViolated + ":" + FacetId;
                    return false;
                }

                reason = null;
                return true;

            case EditFacetKind.Derived:
                if (Text is not null || Selection is not null)
                {
                    reason = EditSurfaceCodes.FacetAmbiguous + ":" + FacetId + ":derived";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(ReadonlyReason))
                {
                    reason = EditSurfaceCodes.FacetAmbiguous + ":" + FacetId + ":derived-reason";
                    return false;
                }

                reason = null;
                return true;

            default:
                reason = EditSurfaceCodes.FacetAmbiguous + ":" + FacetId + ":kind";
                return false;
        }
    }
}
