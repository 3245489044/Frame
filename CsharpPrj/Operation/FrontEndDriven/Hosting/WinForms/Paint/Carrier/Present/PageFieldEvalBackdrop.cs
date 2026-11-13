#nullable enable

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Share.SurfaceVolume.Eval;
using Share.SurfaceVolume.Model;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 求值背景采样口（<see cref="ISurfaceEvalBackdrop"/>）的载体实现：**只含页场**的底图。
/// <para>口径固定 <see cref="SurfaceEvalBackdropSource.PageFieldOnly"/>：采样已烘整窗图会把重叠卡算两次。</para>
/// <para>页场缺失（引擎未产出页场）时退到**页底纯色**：该颜色就是页场缺省时屏幕上真实的背景，
/// 因此它是确定的降级结果而不是猜值；降级本身由调用方记事实（<c>backdrop-uniform</c>），此处不静默。</para>
/// <para>模糊口径：<see cref="Sample"/> 的 <c>blurRadiusPx</c> 由内核按深度给出。本实现预建一条降采样金字塔
/// （1/1、1/2、1/4…），按核宽选层并双线性取样——等价于「先模糊再采样」，逐像素 O(1)，
/// 且同位置同核宽恒同值（幂等），不随调用顺序变化。</para>
/// <para>色彩空间：页场位图是 sRGB8，内核要线性光。解码用 IEC 61966-2-1 的同一式（与内核
/// <c>LinearColor</c> 解码一致），只是本层的**边界解码**：页场只在这里跨一次边界，不存在第二份浮点口径。</para>
/// </summary>
internal sealed class PageFieldEvalBackdrop : ISurfaceEvalBackdrop, IDisposable
{
    private const int MaxLevels = 5;

    private static readonly float[] SrgbToLinear = BuildSrgbToLinear();

    private readonly Level?[] _levels = new Level?[MaxLevels];
    private readonly float _scale;
    private readonly SurfaceVolumeTint _fallback;

    /// <summary>页场位图（原图；各层按需生成，之后只读）。</summary>
    private readonly Bitmap? _pageField;

    private bool _disposed;

    /// <summary>构造。</summary>
    /// <param name="pageField">页场底图（可空；空 ⇒ 用 <paramref name="pageBase"/> 纯色）。</param>
    /// <param name="pageBase">页底色（页场缺失时的确定降级色）。</param>
    /// <param name="scale">像素/DIP。</param>
    internal PageFieldEvalBackdrop(Bitmap? pageField, Color pageBase, float scale)
    {
        _pageField = pageField;
        _scale = scale;
        _fallback = new SurfaceVolumeTint(
            SrgbToLinear[pageBase.R], SrgbToLinear[pageBase.G], SrgbToLinear[pageBase.B]);
    }

    /// <summary>是否有真实页场（false ⇒ 纯色降级）。</summary>
    internal bool HasPageField => _pageField is not null && _pageField.Width > 0 && _pageField.Height > 0;

    /// <inheritdoc />
    public SurfaceEvalBackdropSource Source => SurfaceEvalBackdropSource.PageFieldOnly;

    /// <inheritdoc />
    public SurfaceVolumeTint Sample(float xDip, float yDip, float blurRadiusPx)
    {
        if (_disposed || !HasPageField) return _fallback;

        var radius = blurRadiusPx > 0f && float.IsFinite(blurRadiusPx) ? blurRadiusPx : 0f;
        var level = LevelFor(radius);
        var data = EnsureLevel(level);
        if (data is null) return _fallback;

        // DIP → 该层像素坐标（层 k 的尺度 = scale / 2^k）。
        var factor = _scale / (1 << level);
        var fx = xDip * factor;
        var fy = yDip * factor;
        var width = data.Width;
        var height = data.Height;
        if (width <= 0 || height <= 0) return _fallback;

        if (fx < 0f) fx = 0f;
        if (fy < 0f) fy = 0f;
        if (fx > width - 1) fx = width - 1;
        if (fy > height - 1) fy = height - 1;

        var x0 = (int)fx;
        var y0 = (int)fy;
        var x1 = x0 + 1 < width ? x0 + 1 : x0;
        var y1 = y0 + 1 < height ? y0 + 1 : y0;
        var tx = fx - x0;
        var ty = fy - y0;

        var p00 = data.Pixels[(y0 * width) + x0];
        var p10 = data.Pixels[(y0 * width) + x1];
        var p01 = data.Pixels[(y1 * width) + x0];
        var p11 = data.Pixels[(y1 * width) + x1];

        return new SurfaceVolumeTint(
            Bilinear(p00.LinearR, p10.LinearR, p01.LinearR, p11.LinearR, tx, ty),
            Bilinear(p00.LinearG, p10.LinearG, p01.LinearG, p11.LinearG, tx, ty),
            Bilinear(p00.LinearB, p10.LinearB, p01.LinearB, p11.LinearB, tx, ty));
    }

    private static float Bilinear(float a, float b, float c, float d, float tx, float ty)
    {
        var top = a + ((b - a) * tx);
        var bottom = c + ((d - c) * tx);
        return top + ((bottom - top) * ty);
    }

    /// <summary>核宽 → 金字塔层（层 k 的等效模糊半径约 2^k 像素）。</summary>
    private static int LevelFor(float radiusPx)
        => radiusPx <= 0.75f ? 0 : Math.Min(MaxLevels - 1, (int)Math.Floor(Math.Log(radiusPx, 2d)) + 1);

    /// <summary>取层数据（首次访问时生成；页场原图不动）。</summary>
    private Level? EnsureLevel(int level)
    {
        if (_levels[level] is { } cached) return cached;
        if (_pageField is null) return null;

        var divisor = 1 << level;
        var width = Math.Max(1, (_pageField.Width + divisor - 1) / divisor);
        var height = Math.Max(1, (_pageField.Height + divisor - 1) / divisor);

        using var scaled = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(_pageField, new Rectangle(0, 0, width, height));
        }

        var pixels = ReadLinear(scaled);
        var created = new Level(width, height, pixels);
        _levels[level] = created;
        return created;
    }

    /// <summary>把 sRGB8 位图读成线性光像素（一次 LockBits + LUT；不做二次缩放）。</summary>
    private static SurfaceVolumeTint[] ReadLinear(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var pixels = new SurfaceVolumeTint[width * height];
        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), row, 0, row.Length);
                var offset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var o = x * 4;
                    // 32bppPArgb 内存序 B,G,R,A（预乘）：先还原非预乘色再解码线性。
                    var a = row[o + 3];
                    if (a == 0)
                    {
                        pixels[offset + x] = SurfaceVolumeTint.Black;
                        continue;
                    }

                    var b = row[o];
                    var g = row[o + 1];
                    var r = row[o + 2];
                    if (a != 255)
                    {
                        b = (byte)Math.Min(255, (b * 255 + (a / 2)) / a);
                        g = (byte)Math.Min(255, (g * 255 + (a / 2)) / a);
                        r = (byte)Math.Min(255, (r * 255 + (a / 2)) / a);
                    }

                    pixels[offset + x] = new SurfaceVolumeTint(
                        SrgbToLinear[r], SrgbToLinear[g], SrgbToLinear[b]);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return pixels;
    }

    private static float[] BuildSrgbToLinear()
    {
        var table = new float[256];
        for (var i = 0; i < 256; i++)
        {
            var c = i / 255f;
            table[i] = c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return table;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (var i = 0; i < _levels.Length; i++) _levels[i] = null;
    }

    private sealed record Level(int Width, int Height, SurfaceVolumeTint[] Pixels);
}
