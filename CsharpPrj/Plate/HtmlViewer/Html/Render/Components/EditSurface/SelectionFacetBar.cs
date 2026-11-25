#nullable enable

using System;
using System.Globalization;

namespace UiBackend.Html;

/// <summary>
/// 选择 facet 动作条：摘要 + 动作组，形态复用 <see cref="HtmlSelectionBar"/>（不复制动作条逻辑）。
/// <para>不在渲染层持有选择真值：真值在编辑面侧车（<c>Selections</c>）。</para>
/// </summary>
public static class SelectionFacetBar
{
    /// <summary>渲染选择条（无动作组时只给摘要；动作由 facet 声明给）。</summary>
    public static string Render(int count, string summary, string ariaLabel = "选择")
        => HtmlSelectionBar.Render(new HtmlSelectionBarModel(
            count,
            summary + "（" + count.ToString(CultureInfo.InvariantCulture) + "）",
            Array.Empty<HtmlToolbarGroup>(),
            ariaLabel));
}
