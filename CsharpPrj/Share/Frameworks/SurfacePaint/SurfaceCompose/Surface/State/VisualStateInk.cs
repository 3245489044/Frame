#nullable enable

using System;
using System.Drawing;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 状态墨色表（**载体侧唯一数值来源**）：语义名与 <c>default.css</c> 的 <c>--state-*</c> 一一对应。
/// <para>HTML 走 CSS 变量（浏览器合成）；WinForms 属性面没有 color-mix，只能取同一组比例在 C# 侧合成。
/// 两处比例必须相等，漂移即视为第二套状态表示（由测试比对 CSS 数值兜住）。</para>
/// </summary>
public static class VisualStateInk
{
    /// <summary>悬停墨比例（= CSS <c>--state-hover: fg 6%</c>）。</summary>
    public const float HoverInkRatio = 0.06f;

    /// <summary>按下墨比例（= CSS <c>--state-press: fg 12%</c>）。</summary>
    public const float PressInkRatio = 0.12f;

    /// <summary>焦点/选中环不透明度（= CSS <c>--state-ring: accent 26%</c>）。</summary>
    public const float RingAlpha = 0.26f;

    /// <summary>禁用不透明度（= CSS <c>opacity: .55</c>）。</summary>
    public const float DisabledOpacity = 0.55f;

    /// <summary>
    /// 悬停叠加墨（白 A=26/255）：**整窗状态墨与叶子切片墨的唯一色值**。
    /// <para>两处各写一个数就是「同一状态两种表现」；宿主与叶子都从这里取。</para>
    /// </summary>
    public static readonly Color HoverOverlay = Color.FromArgb(26, 255, 255, 255);

    /// <summary>按下叠加墨（黑 A=36/255）：与 <see cref="HoverOverlay"/> 同一出处。</summary>
    public static readonly Color PressOverlay = Color.FromArgb(36, 0, 0, 0);

    /// <summary>墨色 ARGB（取前景色相 + 给定不透明度）。</summary>
    /// <param name="foregroundArgb">前景色（只用其 RGB）。</param>
    /// <param name="ratio">不透明度比例（0..1）。</param>
    public static int InkArgb(int foregroundArgb, float ratio)
    {
        var alpha = (int)Math.Round(Math.Clamp(ratio, 0f, 1f) * 255f, MidpointRounding.AwayFromZero);
        return (alpha << 24) | (foregroundArgb & 0x00FFFFFF);
    }
}
