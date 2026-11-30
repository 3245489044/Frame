#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using MathematicalAlgorithms.Surface;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 文本墨迹下界（无 minWidth 声明的 Label/Button 的唯一度量点）。
/// <para>为什么需要：布局分配只认声明值，不测量字形 ⇒ 盒子可以合法地窄于「一个字符宽」，
/// WinForms 便逐字折行（本次缺陷 D4/D5 的机制）。这里把「墨迹宽 + 内边距」折算成 DIP 下界，
/// 由 <c>LayoutSystem.ReconcileSiblingGroup</c> 作为未声明 minWidth 时的替代下界。</para>
/// <para>平台读数（Font/Text/Padding/DeviceDpi）只在本层；内核只收 DIP 数值。</para>
/// </summary>
internal static class LayoutTextMinWidth
{
    /// <summary>控件水平内边距（与既有 P2 判据同口径：文本宽 + 16 DIP）。</summary>
    internal const int HorizontalPaddingDip = 16;

    /// <summary>下界上限：超长文本不得独占整行（仍由带宽账记录亏空）。</summary>
    internal const int MaxDip = 480;

    private const int CacheCapacity = 1024;

    private static readonly Dictionary<Key, int> Cache = new();

    private readonly record struct Key(string Text, string FontName, float FontSize, int FontStyle, int Dpi);

    /// <summary>测得的最小外框宽（DIP）；非文本控件 / 空文本 / 不可量 ⇒ 0。</summary>
    internal static int ResolveDip(Control? control, int dpi)
    {
        if (control is null || control.IsDisposed)
            return 0;

        // 仅文本叶控件参与：TextBox/ListView 等的「空文本」不代表盒子里没有内容。
        if (control is not (Label or ButtonBase))
            return 0;

        var text = control.Text;
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        int resolvedDpi = dpi > 0 ? dpi : ProportionalLayoutPolicy.ReferenceDpi;
        var font = control.Font;
        var key = new Key(text, font.Name, font.Size, (int)font.Style, resolvedDpi);
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        var measured = TextRenderer.MeasureText(
            text, font, new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        // DIP↔px 唯一换算 = UiScale（不再在调用点写 96.0 比例）。
        var ui = UiScale.FromDpi(resolvedDpi);
        int padPx = control.Padding.Horizontal + ui.DipToPxRound(HorizontalPaddingDip);
        int totalPx = Math.Max(0, measured.Width) + padPx;
        int dip = (int)Math.Ceiling(ui.PxToDip(totalPx));
        if (dip > MaxDip)
            dip = MaxDip;

        if (Cache.Count >= CacheCapacity)
            Cache.Clear();

        Cache[key] = dip;
        return dip;
    }
}
