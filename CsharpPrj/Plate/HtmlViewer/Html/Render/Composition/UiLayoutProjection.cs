#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace UiBackend.Html;

/// <summary>视图网格声明（列/行轨道 + 轨道数 + 间距 + 窄档 + 最小内容宽）：唯一来源 = 声明面 <c>layout_*</c>；运行期只读。</summary>
/// <param name="ColumnCount">列轨道数（构建期由发射器算定并随产物落盘；禁运行期再算一遍）。</param>
/// <param name="RowCount">行轨道数（同上）。</param>
/// <param name="NarrowColumns">窄档列轨道（容器变窄时的第二份轨道；同表同记录，禁第二个媒体查询各写一份）。</param>
/// <param name="MinContentWidth">网格最小内容宽（低于即横向滚动，而不是把某轨压到 0）。</param>
/// <param name="NarrowBelow">窄档断点（声明值；投影为 CSS 变量，CSS 侧不再硬编码阈值）。</param>
/// <param name="Floors">主档列轨道下限摘要（生成物算定；运行期闭合校验只读，禁二次解析列串）。</param>
/// <param name="NarrowFloors">窄档列轨道下限摘要（同上）。</param>
public sealed record UiLayoutSpec(
    string ViewKey, string Columns, string Rows, string Gap, int ColumnCount = 0, int RowCount = 0,
    string NarrowColumns = "", string MinContentWidth = "", string NarrowBelow = "",
    IReadOnlyList<string>? Floors = null, IReadOnlyList<string>? NarrowFloors = null)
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
/// <param name="Overflow">声明 <c>overflow</c>（<c>auto</c>/<c>hidden</c>/<c>none</c>）。</param>
/// <param name="MinWidth">声明 <c>minWidth</c>（<c>none</c> = 不设置）。</param>
/// <param name="ReadMode">声明 <c>readMode</c>（<c>inline</c>/<c>stacked</c>；窄列可读形态）。</param>
public readonly record struct UiPlacement(
    int Row, int Column, int RowSpan, int ColumnSpan,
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
}

/// <summary>
/// 列槽声明（<c>[Record] faceLayout_*</c> 的投影）：面 → 每列的槽 key 序列 + 逐列堆叠声明。
/// <para>唯一版面语义载体：行号不在此处，由 <see cref="UiLayoutProjection.Resolve"/> 按「本面该列 present 序」派生。</para>
/// </summary>
/// <param name="ViewKey">视图键。</param>
/// <param name="Face">呈现面（view|code|db；词表 = 视图声明 faces）。</param>
/// <param name="Columns">列序 = 列号（1 基）；每项 = 该列槽 key 序列（声明序 = 行序）。</param>
/// <param name="Stack">逐列堆叠声明；false ⇒ 该列 present 区域数必须 ≤1（L4 列槽唯一）。</param>
public sealed record UiFaceLayoutSpec(
    string ViewKey, string Face, IReadOnlyList<IReadOnlyList<string>> Columns, IReadOnlyList<bool> Stack)
{
    /// <summary>列数（轨道数，与 <see cref="UiLayoutSpec.ColumnCount"/> 必须一致）。</summary>
    public int ColumnCount => Columns.Count;

    /// <summary>槽深（该面最大列槽数；行轨道数 = 各面槽深的最大值）。</summary>
    public int Depth
    {
        get
        {
            var depth = 0;
            for (var i = 0; i < Columns.Count; i++) depth = Math.Max(depth, Columns[i].Count);
            return depth;
        }
    }

    /// <summary>第 <paramref name="columnIndex"/>（0 基）列是否允许堆叠。</summary>
    public bool IsStacked(int columnIndex)
        => columnIndex >= 0 && columnIndex < Stack.Count && Stack[columnIndex];
}

/// <summary>
/// 布局单源（**唯一求值点**）：声明坐标 → <see cref="UiPlacement"/> → 属性/变量。
/// <para>L1：每区域恰一格位、不越界、同视图内矩形两两不相交（违规 ⇒ <see cref="LayoutPlan.Codes"/>，禁自动放置兜底）。</para>
/// <para>L2：网格「是否 / 几轨 / 每轨多宽」由 <see cref="GridStyle"/> 一次写入的变量组给出，CSS 侧零轨道字面量。</para>
/// <para>L3：零自动放置 —— 行与列都必须落属性；缺席区域不产容器（集合由主区根 <c>data-absent</c> 承载）。</para>
/// <para>L4：列槽唯一 —— <c>stack=false</c> 的列 present 区域数 ≤1。</para>
/// <para>L5：行由序派生 —— 区域不声明行；<c>row = 本面该列 present 序</c>（1 基）。</para>
/// </summary>
public static class UiLayoutProjection
{
    /// <summary>网格容器标记属性（值 = 视图键；网格样式的唯一挂载点）。</summary>
    public const string GridAttribute = "data-layout-grid";

    /// <summary>区域内文本可读形态属性（<c>inline</c>/<c>stacked</c>；窄列时由声明决定标签/值排布）。</summary>
    public const string ReadAttribute = "data-layout-read";

    /// <summary>网格变量（唯一注入点 = <see cref="GridStyle"/>；CSS 侧只认变量，零轨道字面量）。</summary>
    public const string VarDisplay = "--ui-grid-display";

    public const string VarCols = "--ui-grid-cols";

    public const string VarColsNarrow = "--ui-grid-cols-narrow";

    public const string VarRows = "--ui-grid-rows";

    public const string VarGap = "--ui-grid-gap";

    public const string VarMin = "--ui-grid-min";

    public const string VarMinNarrow = "--ui-grid-min-narrow";

    public const string VarNarrowBelow = "--ui-grid-narrow-below";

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
        if (layout.HasNarrow && NarrowMinContentWidth(layout) is { } narrowMin)
            sb.Append(VarMinNarrow).Append(':').Append(narrowMin).Append(';');
        sb.Append(VarRows).Append(':').Append(layout.Rows).Append(';');
        if (!string.IsNullOrWhiteSpace(layout.Gap)) sb.Append(VarGap).Append(':').Append(layout.Gap).Append(';');
        if (!string.IsNullOrWhiteSpace(layout.MinContentWidth)) sb.Append(VarMin).Append(':').Append(layout.MinContentWidth).Append(';');
        if (!string.IsNullOrWhiteSpace(layout.NarrowBelow)) sb.Append(VarNarrowBelow).Append(':').Append(layout.NarrowBelow).Append(';');
        return sb.ToString();
    }

    /// <summary>
    /// 声明驱动窄档容器查询 CSS（C6 唯一产出点）：阈值与视图键来自声明，CSS 资源侧零字面量阈值。
    /// <para>无窄档、非声明网格、阈值缺失/非法 ⇒ 空串（同时由 <see cref="GridStyleProblems"/> 判红，fail-closed）。</para>
    /// </summary>
    /// <param name="layout">布局声明。</param>
    public static string NarrowCss(UiLayoutSpec layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!layout.IsDeclared || !layout.HasNarrow) return string.Empty;
        var threshold = layout.NarrowBelow?.Trim() ?? string.Empty;
        if (!IsValidNarrowThreshold(threshold)) return string.Empty;

        var viewKey = EscapeCssAttributeValue(layout.ViewKey?.Trim() ?? string.Empty);
        if (viewKey.Length == 0) return string.Empty;

        var selector = "[" + GridAttribute + "=\"" + viewKey + "\"]";
        var css = "@container (max-width: " + threshold + ") { " + selector
                  + " { grid-template-columns: var(" + VarColsNarrow + ", var(" + VarCols + ", 1fr));"
                  + " min-width: var(" + VarMinNarrow + ", var(" + VarMin + ", 0)); } }";
        // 第三档（容器窄于窄档下限）：三/多轨仍放不下 ⇒ 单列堆叠，由 DOM 序承载阅读顺序；
        // 不设 min-width（避免横向溢出），行/列显式格位在堆叠档失效为自动放置。
        if (NarrowMinContentWidth(layout) is { } narrowMin)
        {
            css += " @container (max-width: " + narrowMin + ") { " + selector
                   + " { grid-template-columns: 1fr; min-width: 0; } " + selector + " [data-layout-col]"
                   + " { grid-column: 1; } " + selector + " [data-layout-row] { grid-row: auto; } }";
        }

        return css;
    }

    /// <summary>窄档阈值合法性（只接受声明长度值，杜绝 CSS 注入/非法阈值）。</summary>
    /// <param name="value">阈值文本（如 900px）。</param>
    public static bool IsValidNarrowThreshold(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        var index = 0;
        var dot = false;
        while (index < text.Length)
        {
            var c = text[index];
            if (c == '.' && !dot && index > 0 && index + 1 < text.Length && char.IsDigit(text[index + 1]))
            {
                dot = true;
                index++;
                continue;
            }

            if (!char.IsDigit(c)) break;
            index++;
        }

        if (index == 0) return false;
        var unit = text[index..];
        return unit is "px" or "em" or "rem" or "%" or "vw" or "vh" or "ch" or "ex";
    }

    private static string EscapeCssAttributeValue(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c == '\\' || c == '"') sb.Append('\\').Append(c);
            else if (c is '\r' or '\n') continue;
            else sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// 网格面可渲染性检查（C6）：网格属性必须真的带着非空变量组落到 DOM，
    /// 否则浏览器会静默退化为隐式列 / 块流。返回空 = 可注入；非空 = 可见原因码。
    /// </summary>
    public static IReadOnlyList<string> GridStyleProblems(LayoutPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var problems = new List<string>(2);
        if (plan.Cells.Count == 0) return problems;
        if (!plan.Grid.IsDeclared)
        {
            problems.Add($"grid-style-missing:{plan.Grid.ViewKey}"
                         + $"(columns={plan.Grid.ColumnCount},rows={plan.Grid.RowCount})");
            return problems;
        }

        var style = GridStyle(plan.Grid);
        if (style.Length == 0 || !style.Contains(VarCols + ":", StringComparison.Ordinal))
            problems.Add($"grid-style-empty:{plan.Grid.ViewKey}");
        AppendGridStyleProblems(plan.Grid, style, problems);
        problems.AddRange(WidthClosureProblems(plan.Grid));
        return problems;
    }

    /// <summary>
    /// 网格 DOM 属性校验（C6 单源：<see cref="GridStyleProblems"/> 与 <see cref="LayoutAssert.GridVariables"/> 共用同一套 token/窄档判据）。
    /// </summary>
    public static IReadOnlyList<string> GridAttributeProblems(
        UiLayoutSpec layout, IReadOnlyDictionary<string, string>? attributes)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var codes = new List<string>(0);
        if (!layout.IsDeclared) return codes;
        if (attributes is null
            || !attributes.TryGetValue(GridAttribute, out var gridKey)
            || !string.Equals(gridKey, layout.ViewKey, StringComparison.Ordinal))
        {
            codes.Add("grid-attribute-missing:" + layout.ViewKey);
        }

        if (attributes is null || !attributes.TryGetValue("style", out var style))
        {
            codes.Add("grid-style-missing:" + layout.ViewKey);
            return codes;
        }

        if (!style.Contains(VarDisplay + ":", StringComparison.Ordinal)
            || !style.Contains(VarCols + ":", StringComparison.Ordinal)
            || !style.Contains(VarRows + ":", StringComparison.Ordinal))
        {
            codes.Add("grid-style-incomplete:" + layout.ViewKey);
        }

        AppendNarrowProblems(layout, style, codes);
        return codes;
    }

    /// <summary>网格 token 判据单源：display/cols/rows 完整性 + 窄档阈值/变量。</summary>
    private static void AppendGridStyleProblems(UiLayoutSpec layout, string style, List<string> codes)
    {
        if (!style.Contains(VarDisplay + ":", StringComparison.Ordinal)
            || !style.Contains(VarCols + ":", StringComparison.Ordinal)
            || !style.Contains(VarRows + ":", StringComparison.Ordinal))
        {
            codes.Add("grid-style-incomplete:" + layout.ViewKey);
        }

        AppendNarrowProblems(layout, style, codes);
    }

    private static void AppendNarrowProblems(UiLayoutSpec layout, string style, List<string> codes)
    {
        if (!layout.HasNarrow) return;
        if (string.IsNullOrWhiteSpace(layout.NarrowBelow))
        {
            codes.Add($"grid-narrow-threshold-missing:{layout.ViewKey}");
        }
        else if (!IsValidNarrowThreshold(layout.NarrowBelow))
        {
            codes.Add($"grid-narrow-threshold-invalid:{layout.ViewKey}({layout.NarrowBelow})");
        }
        else if (!style.Contains(VarColsNarrow + ":", StringComparison.Ordinal)
                 || !style.Contains(VarNarrowBelow + ":", StringComparison.Ordinal))
        {
            codes.Add($"grid-narrow-style-missing:{layout.ViewKey}");
        }
    }

    /// <summary>
    /// 网格宽度闭合（运行期复核，与声明器同判据）：minContentWidth 必须托住主档轨道下限和；
    /// 窄档阈值必须托住窄档轨道下限和且不早于主档最小宽（否则中间宽度用普通档必溢出）。
    /// </summary>
    private static IEnumerable<string> WidthClosureProblems(UiLayoutSpec layout)
    {
        var floors = layout.Floors;
        if (floors is not { Count: > 0 }) yield break;
        var gapText = layout.Gap?.Trim() ?? string.Empty;
        double gapPx = 0;
        if (gapText.Length != 0)
        {
            if (PxOf(gapText) is not { } gap) yield break;
            gapPx = gap;
        }

        var gaps = Math.Max(0, floors.Count - 1) * gapPx;
        var floorSum = SumPx(floors);
        var minPx = PxOf(layout.MinContentWidth);
        if (minPx is { } min && floorSum is { } sum)
        {
            var required = sum + gaps;
            if (min + 0.001d < required)
            {
                yield return string.Create(CultureInfo.InvariantCulture,
                    $"grid-min-content-too-small:{layout.ViewKey}({min:0.#}<{required:0.#})");
            }
        }

        if (!layout.HasNarrow) yield break;
        var belowPx = PxOf(layout.NarrowBelow);
        if (belowPx is not { } below) yield break;
        if (layout.NarrowFloors is { Count: > 0 } narrowFloors && SumPx(narrowFloors) is { } narrowSum)
        {
            var required = narrowSum + gaps;
            if (below + 0.001d < required)
            {
                yield return string.Create(CultureInfo.InvariantCulture,
                    $"grid-narrow-tracks-exceed-threshold:{layout.ViewKey}({required:0.#}>{below:0.#})");
            }
        }

        if (minPx is { } declaredMin && below + 0.001d < declaredMin)
        {
            yield return string.Create(CultureInfo.InvariantCulture,
                $"grid-narrow-threshold-below-min:{layout.ViewKey}({below:0.#}<{declaredMin:0.#})");
        }
    }

    private static double? SumPx(IReadOnlyList<string> floors)
    {
        var total = 0d;
        for (var i = 0; i < floors.Count; i++)
        {
            if (PxOf(floors[i]) is not { } px) return null;
            total += px;
        }

        return total;
    }

    private static double? PxOf(string? token)
    {
        var text = (token ?? string.Empty).Trim();
        if (!text.EndsWith("px", StringComparison.Ordinal)) return null;
        return double.TryParse(text[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    /// <summary>
    /// 窄档最小内容宽 = 窄档轨道下限和 + 间距（全部可 px 化时）。用于容器查询内同步覆盖 <c>min-width</c>：
    /// 否则窄窗口已命中窄档、可用宽度介于窄档下限（如 640）与主档最小宽（如 800）之间时仍被 800 撑出横向滚动。
    /// </summary>
    private static string? NarrowMinContentWidth(UiLayoutSpec layout)
    {
        if (layout.NarrowFloors is not { Count: > 0 } floors || SumPx(floors) is not { } sum) return null;
        var gapPx = 0d;
        var gapText = layout.Gap?.Trim() ?? string.Empty;
        if (gapText.Length != 0)
        {
            if (PxOf(gapText) is not { } gap) return null;
            gapPx = gap;
        }

        var required = sum + Math.Max(0, floors.Count - 1) * gapPx;
        return required.ToString("0.###", CultureInfo.InvariantCulture) + "px";
    }

    /// <summary>
    /// 格位求值（**唯一裁决**）：声明网格 × (容器, 格位) 输入 → <see cref="LayoutPlan"/>。
    /// <para>不再 throw：越界/重叠/未声明网格/非法格位一律落 <see cref="LayoutPlan.Codes"/>，由调用方转可见出口。</para>
    /// <para>容器键是输入坐标（不是格位值的一部分）：值对象只描述落位/尺寸，字典键由调用方给出。</para>
    /// </summary>
    public static LayoutPlan Project(
        UiLayoutSpec layout, IReadOnlyList<(string Container, UiPlacement Placement)> cells)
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
        var boxes = new List<(string Container, UiPlacement Placement, int RowEnd, int ColEnd)>(cells.Count);
        for (var i = 0; i < cells.Count; i++)
        {
            var (container, cell) = cells[i];
            if (cell.Row < 1 || cell.Column < 1 || cell.RowSpan < 1 || cell.ColumnSpan < 1)
            {
                codes.Add($"bad-cell:{container}(row={cell.Row},col={cell.Column},"
                          + $"rowSpan={cell.RowSpan},colSpan={cell.ColumnSpan})");
                continue;
            }

            var rowEnd = cell.Row + cell.RowSpan - 1;
            var colEnd = cell.Column + cell.ColumnSpan - 1;
            if (rowEnd > rowCount || colEnd > columnCount)
                codes.Add($"out-of-range:{container}(rowEnd={rowEnd}/{rowCount},colEnd={colEnd}/{columnCount})");

            foreach (var box in boxes)
            {
                if (cell.Row > box.RowEnd || rowEnd < box.Placement.Row) continue;
                if (cell.Column > box.ColEnd || colEnd < box.Placement.Column) continue;
                codes.Add($"overlap:{box.Container}|{container}");
            }

            boxes.Add((container, cell, rowEnd, colEnd));
            result[container] = cell;
        }

        return new LayoutPlan(layout, result, codes);
    }

    /// <summary>
    /// 列槽求值（**唯一裁决**）：网格 × 面列槽 × present 区域 → <see cref="LayoutPlan"/>。
    /// <para>行号 = 本面该列 present 区域的序（1 基，按列槽声明序）；列号 = 槽所在列。</para>
    /// <para>违规不抛：<c>slot-multi</c>（stack=false 列出现多块）/ <c>slot-undeclared</c>（面列槽缺失）/
    /// <c>cell-not-in-slot</c>（区域未被该面列槽登记）一律落 <see cref="LayoutPlan.Codes"/>，由调用方转可见出口。</para>
    /// <para>格位合法性（越界/重叠/非正）仍交 <see cref="Project"/>（唯一判定实现，禁第二份）。</para>
    /// </summary>
    public static LayoutPlan Resolve(
        UiLayoutSpec layout, UiFaceLayoutSpec? faceLayout, IReadOnlyList<(string Container, UiPlacement Sizes)> present)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(present);

        var codes = new List<string>(0);
        var cells = new List<(string Container, UiPlacement Placement)>(present.Count);

        if (!layout.IsDeclared)
        {
            foreach (var (container, sizes) in present) cells.Add((container, sizes));
            return Project(layout, cells);
        }

        if (faceLayout is null)
        {
            // 未声明列槽：所有 present 退化为第 1 行（可见但明确报码，禁静默当「对齐」）。
            codes.Add($"slot-undeclared:{layout.ViewKey}");
            foreach (var (container, sizes) in present)
                cells.Add((container, sizes with { Row = 1 }));
            var fallback = Project(layout, cells);
            return new LayoutPlan(fallback.Grid, fallback.Cells, MergeCodes(codes, fallback.Codes));
        }

        if (faceLayout.ColumnCount != layout.ColumnCount)
        {
            codes.Add($"slot-columns-mismatch:{layout.ViewKey}.{faceLayout.Face}({faceLayout.ColumnCount}/{layout.ColumnCount})");
        }

        var remaining = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (container, _) in present) remaining.Add(container);

        for (var c = 0; c < faceLayout.Columns.Count; c++)
        {
            var slots = faceLayout.Columns[c];
            var stacked = faceLayout.IsStacked(c);
            var row = 0;
            foreach (var slot in slots)
            {
                if (!remaining.Remove(slot)) continue;
                row++;
                if (row > 1 && !stacked)
                {
                    codes.Add($"slot-multi:{layout.ViewKey}.{faceLayout.Face}[{c + 1}]({row})");
                }

                var sizes = FindSizes(present, slot);
                cells.Add((slot, sizes with { Row = row, Column = c + 1, RowSpan = 1 }));
            }
        }

        foreach (var leftover in remaining)
        {
            codes.Add($"cell-not-in-slot:{layout.ViewKey}.{faceLayout.Face}:{leftover}");
            var sizes = FindSizes(present, leftover);
            cells.Add((leftover, sizes with { Row = 1 }));
        }

        var projected = Project(layout, cells);
        return new LayoutPlan(projected.Grid, projected.Cells, MergeCodes(codes, projected.Codes));
    }

    private static UiPlacement FindSizes(IReadOnlyList<(string Container, UiPlacement Sizes)> present, string container)
    {
        for (var i = 0; i < present.Count; i++)
        {
            if (string.Equals(present[i].Container, container, StringComparison.Ordinal)) return present[i].Sizes;
        }

        return new UiPlacement(1, 1, 1, 1);
    }

    private static IReadOnlyList<string> MergeCodes(IReadOnlyList<string> head, IReadOnlyList<string> tail)
    {
        if (tail.Count == 0) return head;
        if (head.Count == 0) return tail;
        var merged = new List<string>(head.Count + tail.Count);
        merged.AddRange(head);
        merged.AddRange(tail);
        return merged;
    }

    /// <summary>
    /// 格位属性集（**唯一产出点**）：格位 4 项 + 可读形态。
    /// <para>缺席不产容器（集合由主区根 <c>data-absent</c> 承载）⇒ 不存在「容器级 hidden」分支。</para>
    /// </summary>
    /// <param name="placement">格位值。</param>
    public static IReadOnlyList<KeyValuePair<string, string>> Attributes(UiPlacement placement)
    {
        var attributes = new List<KeyValuePair<string, string>>(5)
        {
            new("data-layout-row", Int(placement.Row)),
            new("data-layout-col", Int(placement.Column)),
            new("data-layout-row-span", Int(placement.RowSpan)),
            new("data-layout-col-span", Int(placement.ColumnSpan)),
        };
        var readMode = placement.ReadMode?.Trim();
        // 只有 stacked 有 CSS 消费（窄列标签/值上下排）；inline 不产属性（避免「恒产出零消费」）。
        if (string.Equals(readMode, "stacked", StringComparison.OrdinalIgnoreCase))
            attributes.Add(new(ReadAttribute, readMode!));

        return attributes;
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

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}