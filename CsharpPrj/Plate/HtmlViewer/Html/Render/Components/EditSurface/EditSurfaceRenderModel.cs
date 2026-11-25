#nullable enable

using System.Collections.Generic;

namespace UiBackend.Html;

/// <summary>facet 呈现形态（载体侧视图词，与内核 EditFacetKind 同构；层序约束：Plate 不引用 Share）。</summary>
public enum EditFacetViewKind
{
    /// <summary>文本（可写或只读）。</summary>
    Text = 0,

    /// <summary>选择（候选集）。</summary>
    Selection = 1,

    /// <summary>只读派生。</summary>
    Derived = 2,
}

/// <summary>facet 视图行（只读投影）。</summary>
public sealed record EditFacetView(
    string FacetId,
    string Label,
    EditFacetViewKind Kind,
    string Value,
    bool Editable,
    string? ReadonlyReason,
    IReadOnlyList<string>? SelectedKeys = null,
    IReadOnlyList<TextSelectionOptionView>? Options = null,
    bool Single = true,
    string? EmptyReason = null);

/// <summary>块视图（一格一组或一块一组）。</summary>
public sealed record EditSurfaceBlockView(
    string BlockKey,
    string Label,
    string? Status,
    string? Verdict,
    IReadOnlyList<EditFacetView> Facets);

/// <summary>编辑面视图模型（由适配层从内核文档投影；载体不依赖内核类型）。</summary>
public sealed record EditSurfaceViewModel(string Digest, IReadOnlyList<EditSurfaceBlockView> Blocks);

/// <summary>选择候选视图（<c>Selected</c> = 当前选中）。</summary>
public sealed record TextSelectionOptionView(string Key, string Label, string Text, bool Selected);
