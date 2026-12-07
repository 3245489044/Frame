#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Card.Surface.Contract.Scene;
using MathematicalAlgorithms.Surface;

namespace FrontEndDriven.WinForms.Paint.Carrier.Scene;

/// <summary>
/// 控件树 → 文本段（**唯一把控件文字变成层数据的地方**）。
/// <para>为什么必须在这一层：只有载体知道控件文字/字体/颜色；合成器不许解释字体，
/// 文本服务只负责整形。三者分工固定，任何一方越界都会出现第二份度量。</para>
/// <para>坐标系：返回值相对 <c>root</c> 客户区左上角（像素），由调用方加上层原点。</para>
/// <para><b>实验/未接线</b>：当前生产文本由各控件既有绘制链输出；本采集器尚未接入场景合成，
/// 坐标/DPI/裁剪与富文本口径需在启用前与真实帧快照对齐。</para>
/// </summary>
[Obsolete("实验性文本采集器，尚未接入生产场景合成；启用前需核对 DPI、裁剪与富文本。", false)]
internal static class WinFormsTextCollector
{
    /// <summary>收集一个控件子树内的可见文本（含自身）。</summary>
    /// <param name="root">子树根控件。</param>
    /// <param name="scale">DIP → 像素缩放（&gt;0）。</param>
    /// <param name="warnings">原因码收集器。</param>
    internal static IReadOnlyList<SurfaceTextRun> Collect(
        Control? root, float scale, List<string> warnings)
    {
        var runs = new List<SurfaceTextRun>();
        if (root is null || root.IsDisposed) return runs;

        var effectiveScale = scale > 0f ? scale : 1f;
        var origin = root.PointToScreen(Point.Empty);

        Walk(root, origin, effectiveScale, runs, warnings);

        if (runs.Count == 0) warnings.Add("text-collect:none@" + root.GetType().Name);
        return runs;
    }

    private static void Walk(
        Control control, Point origin, float scale, List<SurfaceTextRun> runs, List<string> warnings)
    {
        if (control is null || control.IsDisposed) return;

        if (control.Visible && !string.IsNullOrWhiteSpace(control.Text))
        {
            var location = control.PointToScreen(Point.Empty);
            var style = new SurfaceTextStyle(
                control.Font?.FontFamily?.Name ?? string.Empty,
                UiScale.PointsToPx(control.Font?.SizeInPoints ?? 0f),
                control.Font?.Bold == true ? 700 : 400,
                control.Font?.Italic == true);

            var argb = unchecked((int)0xFF000000)
                       | (control.ForeColor.R << 16)
                       | (control.ForeColor.G << 8)
                       | control.ForeColor.B;

            var x = (location.X - origin.X) * scale;
            var y = (location.Y - origin.Y) * scale;
            var maxWidth = Math.Max(0, control.ClientSize.Width);
            runs.Add(new SurfaceTextRun(control.Text, style, x, y, argb, maxWidth));
        }

        foreach (Control child in control.Controls)
        {
            Walk(child, origin, scale, runs, warnings);
        }
    }
}
