#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Modules.Parsing.Markup;

namespace UiBackend.Html;

/// <summary>视图网格声明（列/行轨道 + 间距）：唯一来源 = 声明面 <c>layout_*</c>；运行期只读。</summary>
public sealed record UiLayoutSpec(string ViewKey, string Columns, string Rows, string Gap)
{
    /// <summary>未声明网格（属性不产；由构建期/门禁判红，禁运行期伪造格位）。</summary>
    public static UiLayoutSpec Empty { get; } = new(string.Empty, string.Empty, string.Empty, string.Empty);

    /// <summary>是否声明了列与行轨道（两者缺一即非声明网格）。</summary>
    public bool IsDeclared => !string.IsNullOrWhiteSpace(Columns) && !string.IsNullOrWhiteSpace(Rows);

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

    /// <summary>列轨道数。</summary>
    public int ColumnCount => UiLayoutProjection.TrackCount(Columns);

    /// <summary>行轨道数。</summary>
    public int RowCount => UiLayoutProjection.TrackCount(Rows);
}

/// <summary>区域格位（声明 → 属性的值对象；行/列/跨全显式）。</summary>
public readonly record struct UiPlacement(string RegionKey, int Row, int Column, int RowSpan, int ColumnSpan);

/// <summary>格位输入（声明面坐标原值；先 <see cref="UiLayoutProjection.Project"/> 校验再发射）。</summary>
/// <summary>格位输入（声明面坐标原值；先 <see cref="UiLayoutProjection.Project"/> 校验再发射）。</summary>
public readonly record struct UiPlacementSource(string RegionKey, int Row, int Column, int RowSpan, int ColumnSpan);

/// <summary>
/// 格位投影（**唯一转换点**）：声明坐标 → <see cref="UiPlacement"/> → <c>data-layout-*</c> 属性。
/// <para>L1：每区域恰一格位、不越界、同视图内矩形两两不相交（违反 ⇒ throw，禁自动放置兜底）。</para>
/// <para>L3：零自动放置 —— 行与列都必须落属性；缺席区域带 <c>data-layout-hidden</c>，不参与网格分配。</para>
/// </summary>
public static class UiLayoutProjection
{
    /// <summary>网格容器标记属性（值 = 视图键；网格样式的唯一挂载点）。</summary>
    public const string GridAttribute = "data-layout-grid";

    /// <summary>格位属性名（门禁判据载体：产出点计数读这一组）。</summary>
    public static readonly string[] PlacementAttributes =
    {
        "data-layout-row", "data-layout-col", "data-layout-row-span", "data-layout-col-span",
    };

    /// <summary>缺席（不参与布局）标记属性。</summary>
    public const string HiddenAttribute = "data-layout-hidden";

    /// <summary>声明坐标 → 格位表（未声明网格 ⇒ 空表；坐标非法/越界/重叠 ⇒ throw）。</summary>
    public static IReadOnlyDictionary<string, UiPlacement> Project(
        UiLayoutSpec layout, IReadOnlyList<UiPlacementSource> sources)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(sources);

        var result = new Dictionary<string, UiPlacement>(sources.Count, StringComparer.Ordinal);
        if (!layout.IsDeclared) return result;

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

            var placement = new UiPlacement(source.RegionKey, source.Row, source.Column, source.RowSpan, source.ColumnSpan);
            boxes.Add((placement, rowEnd, colEnd));
            result[source.RegionKey] = placement;
        }

        return result;
    }

    /// <summary>格位 → 属性（字符串壳路径的唯一发射点）。<paramref name="absentReason"/> 非空 ⇒ 缺席（不占网格）。</summary>
    public static void Apply(MarkupAttrBatch attrs, UiPlacement placement, string? absentReason = null)
    {
        ArgumentNullException.ThrowIfNull(attrs);
        attrs.Add("data-layout-row", Int(placement.Row))
            .Add("data-layout-col", Int(placement.Column))
            .Add("data-layout-row-span", Int(placement.RowSpan))
            .Add("data-layout-col-span", Int(placement.ColumnSpan));
        ApplyAbsence((key, value) => attrs.Data(key, value), absentReason);
    }

    /// <summary>格位 → 属性（节点树路径的唯一发射点；与字符串路径同一组属性）。</summary>
    public static void ApplyTo(IDictionary<string, string> attributes, UiPlacement placement, string? absentReason = null)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        attributes["data-layout-row"] = Int(placement.Row);
        attributes["data-layout-col"] = Int(placement.Column);
        attributes["data-layout-row-span"] = Int(placement.RowSpan);
        attributes["data-layout-col-span"] = Int(placement.ColumnSpan);
        ApplyAbsence((key, value) => attributes["data-" + key] = value!, absentReason);
    }

    /// <summary>缺席载体（TH-23 / NoSilentOutlet）：hidden 标记 + 原因码，两条属性同一处发射。</summary>
    private static void ApplyAbsence(Action<string, string?> write, string? absentReason)
    {
        if (absentReason is null) return;
        write("layout-hidden", "1");
        write("absent", "1");
        write("absent-reason", absentReason);
    }

    /// <summary>轨道串 → 轨道数（括号深度感知：<c>clamp()</c>/<c>minmax()</c> 内空格不是分隔符）。</summary>
    public static int TrackCount(string? tracks)
    {
        if (string.IsNullOrWhiteSpace(tracks)) return 0;
        var count = 0;
        var depth = 0;
        var inToken = false;
        for (var i = 0; i < tracks!.Length; i++)
        {
            var ch = tracks[i];
            if (ch == '(') depth++;
            else if (ch == ')') depth = Math.Max(0, depth - 1);
            else if (char.IsWhiteSpace(ch) && depth == 0)
            {
                inToken = false;
                continue;
            }

            if (!inToken)
            {
                count++;
                inToken = true;
            }
        }

        return count;
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}