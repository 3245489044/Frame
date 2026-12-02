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

/// <summary>引用锚点视图（<c>data-ref-*</c> 的唯一载体；宿主决定命令 id）。</summary>
public sealed record EditRefView(string Kind, string Key, string Label);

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
    string? EmptyReason = null,
    IReadOnlyList<EditRefView>? Refs = null);

/// <summary>块视图（一格一组或一块一组）。</summary>
public sealed record EditSurfaceBlockView(
    string BlockKey,
    string Label,
    string? Status,
    string? Verdict,
    IReadOnlyList<EditFacetView> Facets);

/// <summary>待生效块（草稿中仍为 <c>new:</c> 占位 id 的块；载体只做展示，不解释语义）。</summary>
public sealed record PendingBlockView(string BlockId, string Kind, string Label, string FirstLine);

/// <summary>
/// 编辑面视图模型（由适配层从内核文档投影；载体不依赖内核类型）。
/// <para><see cref="WholeText"/> 非 null ⇒ 整篇单文本框模式（文本 facet 全部进正文，块头/句柄为语法）；
/// null ⇒ 旧逐 facet 模式（保持二进制/测试兼容）。</para>
/// </summary>
public sealed record EditSurfaceViewModel(string Digest, IReadOnlyList<EditSurfaceBlockView> Blocks)
{
    /// <summary>整篇 canonical 文本（初值 = 草稿优先，否则合成文本）。</summary>
    public string? WholeText { get; init; }

    /// <summary>引用跳转命令 id（宿主注入；空 ⇒ 锚点只出数据属性，零点击行为）。</summary>
    public string? RefCommand { get; init; }

    /// <summary>整篇模式顶部语法提示（文案由宿主 loc 注入；空 ⇒ 不渲染）。</summary>
    public string? Hint { get; init; }

    /// <summary>提交未生效提示（<c>new:</c> 残留等；空 ⇒ 不渲染）。</summary>
    public string? Notice { get; init; }

    /// <summary>仍为占位 id 的块数（0 = 无残留；载体侧只用于角标属性）。</summary>
    public int UnappliedNewBlocks { get; init; }

    /// <summary>待生效块列表（块级定位；null/空 ⇒ 不渲染）。</summary>
    public IReadOnlyList<PendingBlockView>? PendingBlocks { get; init; }
}

/// <summary>选择候选视图（<c>Selected</c> = 当前选中）。</summary>
public sealed record TextSelectionOptionView(string Key, string Label, string Text, bool Selected);
