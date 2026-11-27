#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>视图网格声明（列/行轨道 + 轨道数 + 间距）：唯一来源 = 声明面 <c>layout_*</c>；运行期只读。</summary>
/// <param name="ColumnCount">列轨道数（构建期由发射器算定并随产物落盘；禁运行期再算一遍）。</param>
/// <param name="RowCount">行轨道数（同上）。</param>
public sealed record UiLayoutSpec(
    string ViewKey, string Columns, string Rows, string Gap, int ColumnCount = 0, int RowCount = 0)
{
    /// <summary>未声明网格（属性不产；由构建期/门禁判红，禁运行期伪造格位）。</summary>
    public static UiLayoutSpec Empty { get; } = new(string.Empty, string.Empty, string.Empty, string.Empty);

    /// <summary>是否声明了有效网格（轨道串与轨道数同源；缺一即非声明网格）。</summary>
    public bool IsDeclared =>
        ColumnCount > 0 && RowCount > 0
        && !string.IsNullOrWhiteSpace(Columns) && !string.IsNullOrWhiteSpace(Rows);

    /// <summary>网格容器内联样式（列/行/间距；唯一发射点，禁第二份 CSS 常量）。</summary>
    public string GridStyle
    {
        get
        {
            if (!IsDeclared) return string.Empty;
            var sb = new StringBuilder(64);
            sb.Append("grid-template-columns:").Append(Columns).Append(';');
            sb.Append("grid-template-rows:").Append(Rows).Append(';');
            if (!string.IsNullOrWhiteSpace(Gap)) sb.Append("gap:").Append(Gap).Append(';');
            return sb.ToString();
        }
    }
}

/// <summary>区域格位（声明 → 属性的值对象；行/列/跨 + 尺寸三值全显式）。</summary>
/// <param name="Height">声明 <c>maxHeight</c>（<c>none</c> = 不限制）。</param>
/// <param name="Overflow">声明 <c>overflow</c>（<c>auto</c>/<c>hidden</c>）。</param>
public readonly record struct UiPlacement(
    string RegionKey, int Row, int Column, int RowSpan, int ColumnSpan,
    string Height = "", string Overflow = "");

/// <summary>格位输入（声明面坐标与尺寸原值；先 <see cref="UiLayoutProjection.Project"/> 校验再发射）。</summary>
public readonly record struct UiPlacementSource(
    string RegionKey, int Row, int Column, int RowSpan, int ColumnSpan,
    string Height = "", string Overflow = "");

/// <summary>
/// 格位投影（**唯一转换点**）：声明坐标 → <see cref="UiPlacement"/> → <c>data-layout-*</c> 属性。
/// <para>L1：每区域恰一格位、不越界、同视图内矩形两两不相交（违反 ⇒ throw，禁自动放置兜底）。</para>
/// <para>L3：零自动放置 —— 行与列都必须落属性；缺席区域不产容器（集合由主区根 <c>data-absent</c> 承载），
/// 因此不存在「缺席占格」形态。尺寸（<c>maxHeight/overflow</c>）同样只由本类产出（<see cref="SizeStyle"/>），
/// 使「区域内部滚动」而不是「内容溢出压到邻列」。</para>
/// </summary>
public static class UiLayoutProjection
{
    /// <summary>网格容器标记属性（值 = 视图键；网格样式的唯一挂载点）。</summary>
    public const string GridAttribute = "data-layout-grid";

    /// <summary>缺席（不参与网格分配）标记属性。</summary>
    public const string HiddenAttribute = "data-layout-hidden";

    /// <summary>格位 → 声明坐标表。<para>未声明网格：有格位源 ⇒ throw（fail-closed，禁静默退化为自动放置）；无源 ⇒ 空表。</para></summary>
    public static IReadOnlyDictionary<string, UiPlacement> Project(
        UiLayoutSpec layout, IReadOnlyList<UiPlacementSource> sources)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(sources);

        var result = new Dictionary<string, UiPlacement>(sources.Count, StringComparer.Ordinal);
        if (!layout.IsDeclared)
        {
            if (sources.Count == 0) return result;
            throw new InvalidOperationException(
                $"ui-layout: 视图 '{layout.ViewKey}' 有 {sources.Count} 个区域但未声明有效网格"
                + $"（columns='{layout.Columns}', rows='{layout.Rows}',"
                + $" columnsCount={layout.ColumnCount}, rowsCount={layout.RowCount}）"
                + "：格位无来源 ⇒ 拒绝渲染（禁浏览器自动放置兜底）");
        }

        var rowCount = layout.RowCount;
        var columnCount = layout.ColumnCount;
        var boxes = new List<(UiPlacement Placement, int RowEnd, int ColEnd)>(sources.Count);
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (source.Row < 1 || source.Column < 1 || source.RowSpan < 1 || source.ColumnSpan < 1)
            {
                throw new InvalidOperationException(
                    $"ui-layout: region '{source.RegionKey}' 格位非法 (row={source.Row}, col={source.Column},"
                    + $" rowSpan={source.RowSpan}, colSpan={source.ColumnSpan})");
            }

            var rowEnd = source.Row + source.RowSpan - 1;
            var colEnd = source.Column + source.ColumnSpan - 1;
            if (rowEnd > rowCount || colEnd > columnCount)
            {
                throw new InvalidOperationException(
                    $"ui-layout: region '{source.RegionKey}' 越界 (rowEnd={rowEnd}/{rowCount}, colEnd={colEnd}/{columnCount})");
            }

            foreach (var box in boxes)
            {
                if (source.Row > box.RowEnd || rowEnd < box.Placement.Row) continue;
                if (source.Column > box.ColEnd || colEnd < box.Placement.Column) continue;
                throw new InvalidOperationException(
                    $"ui-layout: 格位重叠 region '{box.Placement.RegionKey}' 与 '{source.RegionKey}'（同视图内必须两两不相交）");
            }

            var placement = new UiPlacement(
                source.RegionKey, source.Row, source.Column, source.RowSpan, source.ColumnSpan,
                source.Height, source.Overflow);
            boxes.Add((placement, rowEnd, colEnd));
            result[source.RegionKey] = placement;
        }

        return result;
    }

    /// <summary>
    /// 格位属性集（**唯一产出点**）：格位 4 项 + 缺席 3 项。
    /// <para>字符串壳与节点树两条写通道都只消费本表（禁各自再拼一份属性名/取值）。</para>
    /// </summary>
    /// <param name="placement">格位值。</param>
    /// <param name="absentReason">非空 ⇒ 缺席（hidden + 原因码；不参与网格分配）。</param>
    public static IReadOnlyList<KeyValuePair<string, string>> Attributes(UiPlacement placement, string? absentReason)
    {
        var attributes = new List<KeyValuePair<string, string>>(7)
        {
            new("data-layout-row", Int(placement.Row)),
            new("data-layout-col", Int(placement.Column)),
            new("data-layout-row-span", Int(placement.RowSpan)),
            new("data-layout-col-span", Int(placement.ColumnSpan)),
        };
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
    /// 尺寸内联样式（唯一产出点）：声明 <c>maxHeight</c>/<c>overflow</c> → <c>style</c>。
    /// <para><c>Height=none</c> 视为不限制（不产规则）；空串 = 未声明（不产规则）。</para>
    /// <para>禁在 CSS 里按区域名/按高度值逐条写规则（值域无界 ⇒ 只能是内联，且必须仍由声明驱动）。</para>
    /// </summary>
    public static string SizeStyle(UiPlacement placement)
    {
        var sb = new StringBuilder(32);
        var height = placement.Height?.Trim();
        if (!string.IsNullOrEmpty(height) && !string.Equals(height, "none", StringComparison.OrdinalIgnoreCase))
            sb.Append("max-height:").Append(height).Append(';');
        var overflow = placement.Overflow?.Trim();
        if (!string.IsNullOrEmpty(overflow) && !string.Equals(overflow, "none", StringComparison.OrdinalIgnoreCase))
            sb.Append("overflow:").Append(overflow).Append(';');
        return sb.ToString();
    }

    /// <summary>格位 → 节点树写通道（消费 <see cref="Attributes"/>；与字符串路径同一组属性名与取值）。</summary>
    public static void ApplyTo(IDictionary<string, string> attributes, UiPlacement placement, string? absentReason = null)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        foreach (var pair in Attributes(placement, absentReason)) attributes[pair.Key] = pair.Value;
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}