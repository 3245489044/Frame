#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Card.Surface.Contract.Scene;

namespace FrontEndDriven.WinForms.Paint.Carrier.Text;

/// <summary>
/// GDI+ 整形适配（<see cref="ITextShaper"/> 的载体实现）：**平台细节只在这里**。
/// <para>为什么不自研 CJK 整形/回退：回退表与断行规则属于平台排版器；自研版本必然在
/// 混排/字号跳变处与系统不一致（且无法用像素判据稳定复算）。</para>
/// <para>产物口径：整段文本光栅成**一个** A8 覆盖块（alpha = 覆盖率），坐标原点在块左上；
/// 逐字符推进由合成器按行内宽度顺序使用，不在载体侧另算一遍字距。</para>
/// </summary>
internal sealed class WinFormsTextShaper : ITextShaper
{
    /// <inheritdoc />
    public bool TryShape(
        SurfaceTextRun run, float scale,
        out IReadOnlyList<SurfaceTextGlyph> glyphs, out string code)
    {
        glyphs = Array.Empty<SurfaceTextGlyph>();
        if (run is null || run.IsEmpty)
        {
            code = SurfaceSceneCodes.TextShapeOk;
            return true;
        }

        try
        {
            var px = Math.Max(1, (int)MathF.Round(run.Style.SizeDip * (scale > 0f ? scale : 1f)));
            using var font = CreateFont(run.Style, px);

            int Measure(string text) => Math.Max(1, TextRenderer.MeasureText(
                text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width);

            // 未超宽时保持旧行为：整段一个覆盖块，保留 GDI+ 对整串的字距/连笔。
            if (run.MaxWidthPx <= 0f || Measure(run.Text) <= run.MaxWidthPx)
            {
                if (!TryRasterize(run.Text, font, run.Argb, 0, out var glyph, out code))
                    return false;
                glyphs = new[] { glyph };
                code = SurfaceSceneCodes.TextShapeOk;
                return true;
            }

            var truncated = TruncateToWidthForRegression(
                run.Text, run.MaxWidthPx, text => Measure(text), SurfaceTextLayoutEllipsis);
            if (truncated.Length == 0)
            {
                // 可用宽度连省略号都放不下：这是合法的空可见结果，不是平台整形失败。
                glyphs = Array.Empty<SurfaceTextGlyph>();
                code = SurfaceSceneCodes.TextShapeOk;
                return true;
            }

            // 超宽路径按字素簇产出推进块，块 X 为前序块宽度之和。上层可据此继续截断/对齐，
            // 不会再把一个宽度超标的整块当作最小单位而只剩省略号。
            var blocks = new List<SurfaceTextGlyph>();
            var x = 0;
            foreach (var cluster in EnumerateTextElements(truncated))
            {
                if (!TryRasterize(cluster, font, run.Argb, x, out var glyph, out code))
                    return false;
                blocks.Add(glyph);
                x += glyph.Width;
            }

            glyphs = blocks;
            code = SurfaceSceneCodes.TextShapeOk;
            return true;
        }
        catch (Exception exception)
        {
            code = SurfaceSceneCodes.TextShapeFailed + ":" + exception.GetType().Name;
            glyphs = Array.Empty<SurfaceTextGlyph>();
            return false;
        }
    }

    private const string SurfaceTextLayoutEllipsis = "…";

    /// <summary>
    /// 按字素簇（代理对/组合字符不拆开）计算省略结果；宽度由调用方的平台度量提供。
    /// 供无 UI 的回归测试验证 MaxWidth 契约，不在这里复制第二套字体度量。
    /// </summary>
    internal static string TruncateToWidthForRegression(
        string text, float maxWidthPx, Func<string, float> measureWidth, string ellipsis = SurfaceTextLayoutEllipsis)
    {
        if (string.IsNullOrEmpty(text) || maxWidthPx <= 0f || measureWidth(text) <= maxWidthPx)
            return text;

        var dotsWidth = measureWidth(ellipsis);
        if (dotsWidth > maxWidthPx) return string.Empty;

        var budget = maxWidthPx - dotsWidth;
        var kept = new StringBuilder(text.Length);
        var used = 0f;
        foreach (var cluster in EnumerateTextElements(text))
        {
            var width = measureWidth(cluster);
            if (used + width > budget) break;
            kept.Append(cluster);
            used += width;
        }

        return kept.Append(ellipsis).ToString();
    }

    private static IEnumerable<string> EnumerateTextElements(string text)
    {
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            if (enumerator.Current is string element) yield return element;
        }
    }

    private static bool TryRasterize(
        string text, Font font, int argb, int x, out SurfaceTextGlyph glyph, out string code)
    {
        glyph = null!;
        var measured = TextRenderer.MeasureText(
            text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        var width = Math.Max(1, measured.Width);
        var height = Math.Max(1, measured.Height);

        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.DrawString(
                text, font, Brushes.White, 0f, 0f, StringFormat.GenericTypographic);
        }

        if (!TryReadCoverage(bitmap, out var coverage))
        {
            code = SurfaceSceneCodes.TextShapeFailed + ":lock-bits";
            return false;
        }

        glyph = new SurfaceTextGlyph(x, 0, width, height, argb, coverage);
        code = SurfaceSceneCodes.TextShapeOk;
        return true;
    }

    private static Font CreateFont(SurfaceTextStyle style, int pixelSize)
    {
        var fontStyle = style.Italic ? FontStyle.Italic : FontStyle.Regular;
        if (style.Weight >= 600) fontStyle |= FontStyle.Bold;

        try
        {
            var family = string.IsNullOrWhiteSpace(style.FontFamily)
                ? FontFamily.GenericSansSerif
                : new FontFamily(style.FontFamily);
            return new Font(family, pixelSize, fontStyle, GraphicsUnit.Pixel);
        }
        catch (ArgumentException)
        {
            // 字体族不存在：退到通用无衬线（确定性回退），不静默失败。
            return new Font(FontFamily.GenericSansSerif, pixelSize, fontStyle, GraphicsUnit.Pixel);
        }
    }

    private static bool TryReadCoverage(Bitmap bitmap, out byte[] coverage)
    {
        coverage = Array.Empty<byte>();
        var width = bitmap.Width;
        var height = bitmap.Height;
        var stride = width * 4;
        var row = new byte[stride];

        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            coverage = new byte[width * height];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), row, 0, stride);
                var offset = y * width;
                for (var x = 0; x < width; x++)
                {
                    coverage[offset + x] = row[(x * 4) + 3];
                }
            }

            return true;
        }
        catch (Exception)
        {
            coverage = Array.Empty<byte>();
            return false;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
