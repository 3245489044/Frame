#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace UiBackend.Html;

/// <summary>
/// 屏幕自证（L6，macro 判据）：渲染落地后一次几何回投的**唯一裁决**。
/// <para>判据：① 同面各列首行 top 相等（容差 1px）；② 列内横向不溢出；
/// ③ <c>overflow=auto</c> 的列纵向不溢出（内滚承接）；④ 编辑面首屏可见（top &lt; 视口高）。</para>
/// <para>违规不抛：返回可判码列表，由调用方转可见出口（顶部横幅 + 账本 <c>layout-assert-failed</c>）。</para>
/// </summary>
public static class LayoutAssert
{
    /// <summary>一处几何测量（载体 = <c>measure</c> op 回执；字段名与 bridge.js 回串一致）。</summary>
    public readonly record struct Probe(
        string Name, double X, double Y, double Width, double Height,
        double ClientWidth, double ClientHeight, double ScrollWidth, double ScrollHeight, string Overflow);

    /// <summary>top 对齐容差（px）：亚像素抖动不算错位。</summary>
    public const double TopTolerancePx = 1.0;

    /// <summary>编辑面区域键（L6 ④ 的判据对象；声明面 region-edit）。</summary>
    public const string EditRegionKey = "region-edit";

    /// <summary>
    /// 解析 <c>measure</c> 回执（<c>{x,y,w,h,cw,ch,sw,sh,ov}</c>）；不可解析 ⇒ <c>null</c>（判据不可判，禁当绿）。
    /// </summary>
    public static Probe? Parse(string name, string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            using var doc = JsonDocument.Parse(payload!);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            return new Probe(
                name,
                Num(root, "x"), Num(root, "y"), Num(root, "w"), Num(root, "h"),
                Num(root, "cw"), Num(root, "ch"), Num(root, "sw"), Num(root, "sh"),
                Str(root, "ov"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// L6 判定：输入 = 同一次渲染的 present 区域测量 + 视口高；输出 = 违规码（空 = 通过）。
    /// </summary>
    /// <param name="probes">逐区域测量（缺席区域不该出现 ⇒ 由 L2 另判）。</param>
    /// <param name="viewportHeight">视口高（px）；≤0 ⇒ 首屏判据不可判（返码，禁静默通过）。</param>
    public static IReadOnlyList<string> Evaluate(IReadOnlyList<Probe> probes, double viewportHeight)
    {
        ArgumentNullException.ThrowIfNull(probes);
        var codes = new List<string>(0);
        if (probes.Count == 0)
        {
            codes.Add("probe-empty");
            return codes;
        }

        var firstTop = probes[0].Y;
        for (var i = 1; i < probes.Count; i++)
        {
            if (Math.Abs(probes[i].Y - firstTop) > TopTolerancePx)
            {
                codes.Add($"row-top-mismatch:{probes[0].Name}={Fmt(firstTop)}|{probes[i].Name}={Fmt(probes[i].Y)}");
            }
        }

        foreach (var probe in probes)
        {
            if (probe.ScrollWidth > probe.ClientWidth + TopTolerancePx)
                codes.Add($"overflow-x:{probe.Name}({Fmt(probe.ScrollWidth)}>{Fmt(probe.ClientWidth)})");
            if (string.Equals(probe.Overflow, "auto", StringComparison.OrdinalIgnoreCase)
                && probe.ScrollHeight > probe.ClientHeight + TopTolerancePx)
                codes.Add($"overflow-y:{probe.Name}({Fmt(probe.ScrollHeight)}>{Fmt(probe.ClientHeight)})");
        }

        if (viewportHeight <= 0)
        {
            codes.Add("viewport-undeclared");
        }
        else
        {
            foreach (var probe in probes)
            {
                if (!string.Equals(probe.Name, EditRegionKey, StringComparison.Ordinal)) continue;
                if (probe.Y >= viewportHeight)
                    codes.Add($"edit-below-viewport:{Fmt(probe.Y)}>={Fmt(viewportHeight)}");
            }
        }

        return codes;
    }

    /// <summary>
    /// C6 grid 变量复核：主区根必须带 <c>data-layout-grid=视图键</c> 与完整变量组（display/cols/rows；
    /// 有窄档时还必须带 cols-narrow 与 narrow-below），否则 CSS 会静默退化。
    /// </summary>
    /// <param name="layout">布局声明。</param>
    /// <param name="attributes">主区根属性表。</param>
    public static IReadOnlyList<string> GridVariables(UiLayoutSpec layout, IReadOnlyDictionary<string, string>? attributes)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var codes = new List<string>(0);
        if (!layout.IsDeclared) return codes;
        if (attributes is null
            || !attributes.TryGetValue(UiLayoutProjection.GridAttribute, out var gridKey)
            || !string.Equals(gridKey, layout.ViewKey, StringComparison.Ordinal))
        {
            codes.Add("grid-attribute-missing:" + layout.ViewKey);
        }

        if (attributes is null || !attributes.TryGetValue("style", out var style))
        {
            codes.Add("grid-style-missing:" + layout.ViewKey);
            return codes;
        }

        if (!style.Contains(UiLayoutProjection.VarDisplay + ":", StringComparison.Ordinal)
            || !style.Contains(UiLayoutProjection.VarCols + ":", StringComparison.Ordinal)
            || !style.Contains(UiLayoutProjection.VarRows + ":", StringComparison.Ordinal))
        {
            codes.Add("grid-style-incomplete:" + layout.ViewKey);
        }

        if (layout.HasNarrow)
        {
            if (!UiLayoutProjection.IsValidNarrowThreshold(layout.NarrowBelow))
                codes.Add("grid-narrow-threshold-missing:" + layout.ViewKey);
            if (!style.Contains(UiLayoutProjection.VarColsNarrow + ":", StringComparison.Ordinal)
                || !style.Contains(UiLayoutProjection.VarNarrowBelow + ":", StringComparison.Ordinal))
                codes.Add("grid-narrow-style-missing:" + layout.ViewKey);
        }

        return codes;
    }

    /// <summary>L6 + C6 合并判定：几何回执与主区根 grid 变量同一次判绿。</summary>
    public static IReadOnlyList<string> Evaluate(
        IReadOnlyList<Probe> probes,
        double viewportHeight,
        UiLayoutSpec layout,
        IReadOnlyDictionary<string, string>? gridAttributes)
    {
        var codes = new List<string>(Evaluate(probes, viewportHeight));
        codes.AddRange(GridVariables(layout, gridAttributes));
        return codes;
    }

    private static double Num(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : 0d;

    private static string Str(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string Fmt(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}