#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>视图网格声明（列/行轨道 + 轨道数 + 间距 + 窄档 + 最小内容宽）：唯一来源 = 声明面 <c>layout_*</c>；运行期只读。</summary>
/// <param name="ColumnCount">列轨道数（构建期由发射器算定并随产物落盘；禁运行期再算一遍）。</param>
/// <param name="RowCount">行轨道数（同上）。</param>
/// <param name="NarrowColumns">窄档列轨道（容器变窄时的第二份轨道；同表同记录，禁第二个媒体查询各写一份）。</param>
/// <param name="MinContentWidth">网格最小内容宽（低于即横向滚动，而不是把某轨压到 0）。</param>
public sealed record UiLayoutSpec(
    string ViewKey, string Columns, string Rows, string Gap, int ColumnCount = 0, int RowCount = 0,
    string NarrowColumns = "", string MinContentWidth = "")
{
    /// <summary>未声明网格（属性不产；由构建期/门禁判红，禁运行期伪造格位）。</summary>
    public static UiLayoutSpec Empty { get; } = new(string.Empty, string.Empty, string.Empty, string.Empty);

    /// <summary>是否声明了有效网格（轨道串与轨道数同源；缺一即非声明网格）。</summary>
    public bool IsDeclared =>
        ColumnCount > 0 && RowCount > 0
        && !string.IsNullOrWhiteSpace(Columns) && !string.IsNullOrWhiteSpace(Rows);

    /// <summary>是否声明窄档（容器变窄时的替代轨道；由 CSS 媒体查询择一，CSS 侧零轨道字面量）。</summary>
    public bool HasNarrow => !string.IsNullOrWhiteSpace(NarrowColumns);
}

/// <summary>区域格位（**唯一格位类型**：声明 → 属性的值对象；行/列/跨 + 尺寸/可读形态全显式）。</summary>
/// <param name="Height">声明 <c>maxHeight</c>（<c>none</c> = 不限制）。</param>
/// <param name="Overflow">声明 <c>overflow</c>（<c>auto</c>/<c>hidden</c>）。</param>
/// <param name="MinWidth">声明 <c>minWidth</c>（<c>none</c> = 不设置）。</param>
/// <param name="ReadMode">声明 <c>readMode</c>（<c>inline</c>/<c>stacked</c>；窄列可读形态）。</param>
public readonly record struct UiPlacement(
    string RegionKey, int Row, int Column, int RowSpan, int ColumnSpan,
    string Height = "", string Overflow = "", string MinWidth = "", string ReadMode = "");

/// <summary>
/// 一次布局求值的产物（**唯一裁决**）：网格声明 + 格位表（与输入同序同数）+ 违规码。
/// <para>违规码非空 ⇒ 布局不可用；由调用方转可见出口（禁浏览器自动放置兜底、禁静默降级）。</para>
/// </summary>
public sealed record LayoutPlan(
    UiLayoutSpec Grid,
    IReadOnlyDictionary<string, UiPlacement> Cells,
    IReadOnlyList<string> Codes)
{
    /// <summary>无违规。</summary>
    public bool IsValid => Codes.Count == 0;

    /// <summary>空计划（未声明网格且无格位输入）。</summary>
    public static LayoutPlan Empty { get; } = new(
        UiLayoutSpec.Empty,
        new Dictionary<string, UiPlacement>(StringComparer.Ordinal),
        Array.Empty<string>());
}

/// <summary>
/// 布局单源（**唯一求值点**）：声明坐标 → <see cref="UiPlacement"/> → 属性/变量。
/// <para>L1：每区域恰一格位、不越界、同视图内矩形两两不相交（违规 ⇒ <see cref="LayoutPlan.Codes"/>，禁自动放置兜底）。</para>
/// <para>L2：网格「是否 / 几轨 / 每轨多宽」由 <see cref="GridStyle"/> 一次写入的变量组给出，CSS 侧零轨道字面量。</para>
/// <para>L3：零自动放置 —— 行与列都必须落属性；缺席区域不产容器（集合由主区根 <c>data-absent</c> 承载）。</para>
/// </summary>
public static class UiLayoutProjection
{
    /// <summary>网格容器标记属性（值 = 视图键；网格样式的唯一挂载点）。</summary>
    public const string GridAttribute = "data-layout-grid";

    /// <summary>缺席（不参与网格分配）标记属性。</summary>
    public const string HiddenAttribute = "data-layout-hidden";

    /// <summary>区域内文本可读形态属性（<c>inline</c>/<c>stacked</c>；窄列时由声明决定标签/值排布）。</summary>
    public const string ReadAttribute = "data-layout-read";

    /// <summary>网格变量（唯一注入点 = <see cref="GridStyle"/>；CSS 侧只认变量，零轨道字面量）。</summary>
    public const string VarDisplay = "--ui-grid-display";

    public const string VarCols = "--ui-grid-cols";

    public const string VarColsNarrow = "--ui-grid-cols-narrow";

    public const string VarRows = "--ui-grid-rows";

    public const string VarGap = "--ui-grid-gap";

    public const string VarMin = "--ui-grid-min";

    /// <summary>区域变量（唯一注入点 = <see cref="CellStyle"/>）。</summary>
    public const string VarCellHeight = "--ui-layout-h";

    public const string VarCellOverflow = "--ui-layout-overflow";

    public const string VarCellMinWidth = "--ui-layout-minw";

    /// <summary>
    /// 网格面（**唯一注入点**）：<c>data-layout-grid</c> + 一组 CSS 变量。
    /// <para>CSS 侧零轨道字面量（只写 <c>var(--ui-grid-*)</c>）⇒「是不是网格 / 几轨 / 每轨多宽」由同一次赋值给出，
    /// 不允许出现「有 grid 无轨道」的半网格态（L2）。</para>
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> GridFaceAttributes(UiLayoutSpec layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var attributes = new List<KeyValuePair<string, string>>(2);
        if (!layout.IsDeclared) return attributes;
        attributes.Add(new(GridAttribute, layout.ViewKey));
        var style = GridStyle(layout);
        if (style.Length != 0) attributes.Add(new("style", style));
        return attributes;
    }

    /// <summary>网格变量串（display 与轨道绑在同一变量组上：缺变量时 display 退化为 block，而不是无轨 grid）。</summary>
    public static string GridStyle(UiLayoutSpec layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!layout.IsDeclared) return string.Empty;
        var sb = new StringBuilder(160);
        sb.Append(VarDisplay).Append(":grid;");
        sb.Append(VarCols).Append(':').Append(layout.Columns).Append(';');
        if (layout.HasNarrow) sb.Append(VarColsNarrow).Append(':').Append(layout.NarrowColumns).Append(';');
        sb.Append(VarRows).Append(':').Append(layout.Rows).Append(';');
        if (!string.IsNullOrWhiteSpace(layout.Gap)) sb.Append(VarGap).Append(':').Append(layout.Gap).Append(';');
        if (!string.IsNullOrWhiteSpace(layout.MinContentWidth)) sb.Append(VarMin).Append(':').Append(layout.MinContentWidth).Append(';');
        return sb.ToString();
    }

    /// <summary>
    /// 格位求值（**唯一裁决**）：声明网格 × 格位输入 → <see cref="LayoutPlan"/>。
    /// <para>不再 throw：越界/重叠/未声明网格/非法格位一律落 <see cref="LayoutPlan.Codes"/>，由调用方转可见出口。</para>
    /// </summary>
    public static LayoutPlan Project(UiLayoutSpec layout, IReadOnlyList<UiPlacement> cells)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(cells);

        var result = new Dictionary<string, UiPlacement>(cells.Count, StringComparer.Ordinal);
        var codes = new List<string>(0);
        if (!layout.IsDeclared)
        {
            if (cells.Count != 0)
            {
                codes.Add($"undeclared-grid:{layout.ViewKey}(columns='{layout.Columns}',rows='{layout.Rows}',"
                          + $"cols={layout.ColumnCount},rows={layout.RowCount},cells={cells.Count})");
            }

            return new LayoutPlan(layout, result, codes);
        }

        var rowCount = layout.RowCount;
        var columnCount = layout.ColumnCount;
        var boxes = new List<(UiPlacement Placement, int RowEnd, int ColEnd)>(cells.Count);
        for (var i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            if (cell.Row < 1 || cell.Column < 1 || cell.RowSpan < 1 || cell.ColumnSpan < 1)
            {
                codes.Add($"bad-cell:{cell.RegionKey}(row={cell.Row},col={cell.Column},"
                          + $"rowSpan={cell.RowSpan},colSpan={cell.ColumnSpan})");
                continue;
            }

            var rowEnd = cell.Row + cell.RowSpan - 1;
            var colEnd = cell.Column + cell.ColumnSpan - 1;
            if (rowEnd > rowCount || colEnd > columnCount)
                codes.Add($"out-of-range:{cell.RegionKey}(rowEnd={rowEnd}/{rowCount},colEnd={colEnd}/{columnCount})");

            foreach (var box in boxes)
            {
                if (cell.Row > box.RowEnd || rowEnd < box.Placement.Row) continue;
                if (cell.Column > box.ColEnd || colEnd < box.Placement.Column) continue;
                codes.Add($"overlap:{box.Placement.RegionKey}|{cell.RegionKey}");
            }

            boxes.Add((cell, rowEnd, colEnd));
            result[cell.RegionKey] = cell;
        }

        return new LayoutPlan(layout, result, codes);
    }

    /// <summary>
    /// 格位属性集（**唯一产出点**）：格位 4 项 + 缺席 3 项。
    /// <para>字符串壳与节点树两条写通道都只消费本表（禁各自再拼一份属性名/取值）。</para>
    /// </summary>
    /// <param name="placement">格位值。</param>
    /// <param name="absentReason">非空 ⇒ 缺席（hidden + 原因码；不参与网格分配）。</param>
    public static IReadOnlyList<KeyValuePair<string, string>> Attributes(UiPlacement placement, string? absentReason)
    {
        var attributes = new List<KeyValuePair<string, string>>(8)
        {
            new("data-layout-row", Int(placement.Row)),
            new("data-layout-col", Int(placement.Column)),
            new("data-layout-row-span", Int(placement.RowSpan)),
            new("data-layout-col-span", Int(placement.ColumnSpan)),
        };
        var readMode = placement.ReadMode?.Trim();
        if (!string.IsNullOrEmpty(readMode) && !string.Equals(readMode, "none", StringComparison.OrdinalIgnoreCase))
            attributes.Add(new(ReadAttribute, readMode));
        if (absentReason is not null)
        {
            attributes.Add(new(HiddenAttribute, "1"));
            attributes.Add(new("data-absent", "1"));
            attributes.Add(new("data-absent-reason", absentReason));
        }

        return attributes;
    }

    /// <summary>格位 → 字符串壳写通道（消费 <see cref="Attributes"/>）。</summary>
    public static void Apply(MarkupAttrBatch attrs, UiPlacement placement, string? absentReason = null)
    {
        ArgumentNullException.ThrowIfNull(attrs);
        foreach (var pair in Attributes(placement, absentReason)) attrs.Add(pair.Key, pair.Value);
    }

    /// <summary>
    /// 区域尺寸/可读形态（**唯一产出点**）：声明 <c>maxHeight</c>/<c>overflow</c>/<c>minWidth</c> → CSS 变量。
    /// <para>值域无界（78vh/70vh…）⇒ 只能走变量；CSS 侧按 <c>--ui-layout-*</c> 消费，禁按区域名/按值逐条写规则。</para>
    /// <para><c>none</c> 与空串都不产规则（不设置 = 取 CSS 常量默认）。</para>
    /// </summary>
    public static string CellStyle(UiPlacement placement)
    {
        var sb = new StringBuilder(48);
        AppendVar(sb, VarCellHeight, placement.Height);
        AppendVar(sb, VarCellOverflow, placement.Overflow);
        AppendVar(sb, VarCellMinWidth, placement.MinWidth);
        return sb.ToString();
    }

    private static void AppendVar(StringBuilder sb, string name, string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || string.Equals(text, "none", StringComparison.OrdinalIgnoreCase)) return;
        sb.Append(name).Append(':').Append(text).Append(';');
    }

    /// <summary>格位 → 节点树写通道（消费 <see cref="Attributes"/>；与字符串路径同一组属性名与取值）。</summary>
    public static void ApplyTo(IDictionary<string, string> attributes, UiPlacement placement, string? absentReason = null)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        foreach (var pair in Attributes(placement, absentReason)) attributes[pair.Key] = pair.Value;
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}