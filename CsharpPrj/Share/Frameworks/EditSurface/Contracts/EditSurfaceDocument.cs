using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>
/// 编辑块规格：一个块可有多个 facet（文本/选择/只读共处），顺序 = 声明序。
/// </summary>
/// <param name="BlockId">稳定 id（禁行号/下标）。</param>
/// <param name="Kind">块类（受控词由调用方声明；Frame 只作不透明标签）。</param>
/// <param name="Label">块头元信息（只读；用户改头 ⇒ 解析拒绝）。</param>
/// <param name="Subject">实体引用（可空）。</param>
/// <param name="Facets">facet 集（声明序）。</param>
/// <param name="Order">稳定排序主键。</param>
/// <param name="ParentBlockId">归属块（视图分组用；根块为 null）。</param>
/// <param name="IsCellRoot">是否视图格根。</param>
/// <param name="Status">状态词（仅根块用；可空）。</param>
/// <param name="Verdict">判定词（仅根块用；可空）。</param>
public sealed record EditBlockSpec(
    string BlockId,
    string Kind,
    string Label,
    EditSubject? Subject,
    IReadOnlyList<EditFacetSpec> Facets,
    int Order = 0,
    string? ParentBlockId = null,
    bool IsCellRoot = false,
    string? Status = null,
    string? Verdict = null);

/// <summary>编辑面事实集（<c>Compose</c> 的全部输入；领域层唯一投影点产出）。</summary>
public sealed record EditSurfaceFacts(
    string ViewKey,
    string FocusKey,
    string DigestSeed,
    int Revision,
    IReadOnlyList<EditBlockSpec> Blocks);

/// <summary>
/// 编辑面文档：<see cref="Text"/> = TextFacet 的 canonical 文本；
/// <see cref="Selections"/> = SelectionFacet 的侧车（键 = <c>blockId/facetId</c>）；
/// <see cref="Digest"/> 覆盖「文本 + 选择」。
/// </summary>
public sealed record EditSurfaceDocument(
    string Text,
    IReadOnlyList<EditBlockSpec> Blocks,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Selections,
    string Digest,
    int Revision)
{
    /// <summary>取某 facet 的选中键（未声明 ⇒ 空集）。</summary>
    public IReadOnlyList<string> SelectedKeysOf(string blockId, string facetId)
        => Selections.TryGetValue(EditSurfaceKey.Of(blockId, facetId), out var keys) ? keys : Array.Empty<string>();
}

/// <summary>一次编辑操作的基类：定位 = block + facet。</summary>
public abstract record EditOp(string BlockId, string FacetId);

/// <summary>写文本 facet（整段覆写；<paramref name="BaseValue"/> 为基准内容，供并发复核）。</summary>
/// <param name="Target">写目标（域分派只在 handler；Frame 不解释域语义）。</param>
public sealed record SetTextOp(
    string BlockId, string FacetId, string Value, string? BaseValue, EditTarget? Target = null)
    : EditOp(BlockId, FacetId);

/// <summary>写选择 facet（整集覆写；<paramref name="BaseRevision"/> 为 provider 基准版本）。</summary>
/// <param name="SourceId">provider 注册键（handler 据此解析来源）。</param>
/// <param name="Scope">provider 作用域（领域容器/轮键）。</param>
/// <param name="Slot">provider 槽（选择维度）。</param>
public sealed record SetSelectionOp(
    string BlockId,
    string FacetId,
    IReadOnlyList<string> SelectedKeys,
    string? BaseRevision,
    string SourceId = "",
    string Scope = "",
    string Slot = "")
    : EditOp(BlockId, FacetId);

/// <summary>编辑面故障（受控码 + 定位）。</summary>
public sealed record EditFault(string Code, string Detail, string BlockId, string? FacetId);

/// <summary>写计划：变更操作集（block 序 → facet 序）+ 基准摘要。</summary>
public sealed record EditSurfacePlan(IReadOnlyList<EditOp> Ops, string BaseDigest);

/// <summary>只读视图格中的一行（一个 facet 的只读投影）。</summary>
public sealed record EditSurfaceCellLine(
    string FacetId,
    string Label,
    EditFacetKind Kind,
    string Value,
    bool Editable,
    string? ReadonlyReason);

/// <summary>只读视图格（一格一组：根块 + 其子块）。</summary>
public sealed record EditSurfaceCell(
    string CellKey,
    string Kind,
    string Label,
    string? Status,
    string? Verdict,
    IReadOnlyList<EditSurfaceCellLine> Lines);
