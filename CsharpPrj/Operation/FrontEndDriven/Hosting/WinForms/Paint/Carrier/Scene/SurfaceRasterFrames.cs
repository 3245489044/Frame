#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Card.Surface.Contract;
using Card.Surface.Contract.Scene;

namespace FrontEndDriven.WinForms.Paint.Carrier.Scene;

/// <summary>
/// 位图 ↔ 光栅帧（**跨边界唯一换算点**）：BGRA/预乘 ↔ RGBA/直序。
/// <para>为什么必须唯一：合成器的 source-over 公式假定直序 alpha；GDI+ 位图默认预乘。
/// 两处各写一次反预乘 ⇒ 半透明像素出现两份数值（CPU/GPU 观感分叉的常见来源）。</para>
/// </summary>
internal static class SurfaceRasterFrames
{
    /// <summary>位图 → 光栅帧（直序 RGBA8；失败给原因码不抛）。</summary>
    /// <param name="bitmap">源位图（32bppArgb / 32bppPArgb 均可）。</param>
    /// <param name="code">失败原因码（成功为空串）。</param>
    internal static SurfaceRasterFrame? FromBitmap(Bitmap? bitmap, out string code)
    {
        code = string.Empty;
        if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            code = SurfaceSceneCodes.ContentSizeMismatch + ":bitmap";
            return null;
        }

        var width = bitmap.Width;
        var height = bitmap.Height;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        var row = new byte[stride];

        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), row, 0, stride);
                var offset = y * stride;
                for (var x = 0; x < width; x++)
                {
                    var source = x * 4;
                    var target = offset + source;
                    var alpha = row[source + 3];
                    pixels[target] = Unpremultiply(row[source + 2], alpha);
                    pixels[target + 1] = Unpremultiply(row[source + 1], alpha);
                    pixels[target + 2] = Unpremultiply(row[source], alpha);
                    pixels[target + 3] = alpha;
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return new SurfaceRasterFrame(width, height, stride, SurfaceRasterFormat.SrgbRgba8, pixels);
    }

    /// <summary>
    /// 光栅帧 → 位图目标（整帧覆盖；失败给原因码不抛）。
    /// <para>实验/未接线：生产呈现走 Present 宿主的直接像素链；此 Blit 仅供离线/测试回填，
    /// 启用前需补 stride、裁剪与实际 DPI 验证。</para>
    /// </summary>
    /// <param name="frame">合成帧。</param>
    /// <param name="target">目标位图（尺寸须 ≥ 帧；多余区域不动）。</param>
    /// <param name="code">失败原因码（成功为空串）。</param>
    internal static bool Blit(SurfaceRasterFrame? frame, Bitmap? target, out string code)
    {
        code = string.Empty;
        if (frame is null || target is null || target.Width < frame.Width || target.Height < frame.Height)
        {
            code = SurfaceSceneCodes.ContentSizeMismatch + ":blit";
            return false;
        }

        var pixels = frame.Pixels.Span;
        var data = target.LockBits(
            new Rectangle(0, 0, frame.Width, frame.Height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[frame.Width * 4];
            for (var y = 0; y < frame.Height; y++)
            {
                var sourceRow = y * frame.StrideBytes;
                for (var x = 0; x < frame.Width; x++)
                {
                    var source = sourceRow + (x * 4);
                    var targetOffset = x * 4;
                    var alpha = pixels[source + 3];
                    row[targetOffset] = Premultiply(pixels[source + 2], alpha);
                    row[targetOffset + 1] = Premultiply(pixels[source + 1], alpha);
                    row[targetOffset + 2] = Premultiply(pixels[source], alpha);
                    row[targetOffset + 3] = alpha;
                }

                Marshal.Copy(row, 0, data.Scan0 + (y * data.Stride), row.Length);
            }

            return true;
        }
        finally
        {
            target.UnlockBits(data);
        }
    }

    private static byte Unpremultiply(byte value, byte alpha)
        => alpha == 0 ? (byte)0 : (byte)Math.Min(255, (value * 255 + (alpha / 2)) / alpha);

    private static byte Premultiply(byte value, byte alpha)
        => (byte)((value * alpha + 127) / 255);
}
