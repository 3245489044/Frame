using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>功能事实集（<c>Compose</c> 的全部输入；领域层唯一投影点产出）。</summary>
public sealed record FeatureFacts(
    string ViewKey,
    string FocusKey,
    string DigestSeed,
    int Revision,
    IReadOnlyList<FeatureSpec> Blocks);

/// <summary>
/// 功能文档：<see cref="Text"/> = TextFacet 的 canonical 文本；
/// <see cref="Selections"/> = SelectionFacet 的侧车（键 = <c>blockId/facetId</c>）；
/// <see cref="Digest"/> 覆盖「文本 + 选择」。
/// </summary>
public sealed record FeatureDocument(
    string Text,
    IReadOnlyList<FeatureSpec> Blocks,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Selections,
    string Digest,
    int Revision)
{
    /// <summary>取某 facet 的选中键（未声明 ⇒ 空集）。</summary>
    public IReadOnlyList<string> SelectedKeysOf(string blockId, string facetId)
        => Selections.TryGetValue(FeatureKey.Of(blockId, facetId), out var keys) ? keys : Array.Empty<string>();
}

/// <summary>只读视图格中的一行（一个 facet 的只读投影）。</summary>
public sealed record FeatureCellLine(
    string FacetId,
    string Label,
    FeatureFacetKind Kind,
    string Value,
    bool Editable,
    string? ReadonlyReason);

/// <summary>只读视图格（一格一组：根功能 + 其子功能）。</summary>
public sealed record FeatureCell(
    string CellKey,
    string Kind,
    string Label,
    string? Status,
    string? Verdict,
    IReadOnlyList<FeatureCellLine> Lines);
