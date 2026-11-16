using System;
using System.Drawing;
using UiBackend;

namespace Plate.HtmlViewer;

/// <summary>
/// 从生效 CSS 提取背景色（<c>--bg</c>）供 WebView2 <c>DefaultBackgroundColor</c> 锚定。
/// <para>唯一写者是 <c>SurfaceThemeRuntime</c>（玻璃帧写 <c>transparent</c>，非玻璃帧写 page_fill）；
/// 本类只做「读最后一条」，不再自带回落：<c>transparent</c> 是显式决策，映射为
/// <see cref="Color.Transparent"/>，禁止回落成不透明值（否则透明 CSS 与控制器背景从未同时成立）。</para>
/// <para>纯函数（CSS 扫描），不触碰 DOM；无 <c>--bg</c> 时返回 null（由调用方保留宿主默认）。</para>
/// </summary>
public static class HtmlThemeBackground
{
    /// <summary>背景变量名（唯一字面量）。</summary>
    private const string BackgroundVariable = "--bg";

    /// <summary>透明关键字（CSS 合法值；不许交给颜色解析器当失败处理）。</summary>
    private const string Transparent = "transparent";

    /// <summary>按模式取生效 CSS 中的背景色（级联仿真：Dark 全量源序最后一条；Light 剔除深色媒体块后最后一条）。</summary>
    /// <param name="css">完整生效 CSS。</param>
    /// <param name="mode">主题模式。</param>
    public static Color? Resolve(string? css, ThemeMode mode)
    {
        var raw = CssVars.TryLast(css, BackgroundVariable, excludeDarkMedia: mode != ThemeMode.Dark);
        if (raw is null) return null;

        var text = raw.Trim();
        if (string.Equals(text, Transparent, StringComparison.OrdinalIgnoreCase)) return Color.Transparent;

        return ParseColor(text);
    }

    /// <summary>色值 ⇒ Color：统一走 <see cref="SurfaceColor"/>（CSS 8 位 = RRGGBBAA，禁在此另写一套）。</summary>
    private static Color? ParseColor(string? s)
        => SurfaceColor.TryParseCssColor(s, out var argb) ? Color.FromArgb(argb) : null;
}