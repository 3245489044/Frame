#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Card.Surface.Contract;

namespace Share.SurfacePaint.Compat;

/// <summary>
/// <see cref="SurfaceRasterFrame"/> → GDI+ 位图的**唯一适配点**（载体只上传/贴图，不重算像素）。
/// <para>像素真源 = 引擎侧 CPU 合成（Card.Surface）；本类只做通道序转换（RGBA → GDI 内存序 B,G,R,A）。</para>
/// <para>只接受 sRGB 8 位直序；线性浮点帧必须由调用方先编码，禁止在这里隐式转色。</para>
/// </summary>
public static class SurfaceRasterFrameBitmap
{
    /// <summary>复制到新建位图（Format32bppArgb；尺寸与帧一致）。</summary>
    /// <param name="frame">光栅帧（sRGB RGBA8）。</param>
    public static Bitmap ToBitmap(SurfaceRasterFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb);
        try
        {
            CopyTo(frame, bitmap);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 位图 → 新建光栅帧（**<see cref="ToBitmap"/> 的逆**）：GDI 内存序 B,G,R,A 还原为直序 R,G,B,A。
    /// <para>只接受 32bppArgb；直序帧不预乘，禁止在这里做「预乘/反预乘」（会破坏 pixel 不变量）。</para>
    /// </summary>
    /// <param name="bitmap">源位图（Format32bppArgb）。</param>
    public static SurfaceRasterFrame ToFrame(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.PixelFormat != PixelFormat.Format32bppArgb)
        {
            throw new NotSupportedException(
                "surface-raster-frame:bitmap-format-unsupported:" + bitmap.PixelFormat);
        }

        var width = bitmap.Width;
        var height = bitmap.Height;
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException($"位图尺寸 {width}x{height} 不可成像", nameof(bitmap));
        }

        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[stride];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, stride);
                var target = y * stride;
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 4;
                    // 源 = B,G,R,A（GDI 32bppArgb 内存序）→ 直序 R,G,B,A。
                    pixels[target + offset] = row[offset + 2];
                    pixels[target + offset + 1] = row[offset + 1];
                    pixels[target + offset + 2] = row[offset];
                    pixels[target + offset + 3] = row[offset + 3];
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return new SurfaceRasterFrame(width, height, stride, SurfaceRasterFormat.SrgbRgba8, pixels);
    }

    /// <summary>把帧复制进既有位图（必须同尺寸；不改像素格式以外的元数据）。</summary>
    /// <param name="frame">光栅帧（sRGB RGBA8）。</param>
    /// <param name="target">目标位图（Format32bppArgb）。</param>
    public static void CopyTo(SurfaceRasterFrame frame, Bitmap target)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(target);

        if (frame.Format != SurfaceRasterFormat.SrgbRgba8)
        {
            throw new NotSupportedException(
                "surface-raster-frame:format-unsupported:" + frame.Format + "（适配层只接受 SrgbRgba8）");
        }

        if (target.Width != frame.Width || target.Height != frame.Height)
        {
            throw new ArgumentException(
                $"目标位图尺寸 {target.Width}x{target.Height} 与帧 {frame.Width}x{frame.Height} 不一致",
                nameof(target));
        }

        var data = target.LockBits(
            new Rectangle(0, 0, frame.Width, frame.Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var rowBytes = frame.Width * 4;
            var source = frame.Pixels;
            var row = new byte[rowBytes];
            for (var y = 0; y < frame.Height; y++)
            {
                var sourceRow = source.Span.Slice(y * frame.StrideBytes, rowBytes);
                for (var x = 0; x < frame.Width; x++)
                {
                    var offset = x * 4;
                    // 源 = R,G,B,A（直序）→ GDI 32bppArgb 内存序 = B,G,R,A。
                    row[offset] = sourceRow[offset + 2];
                    row[offset + 1] = sourceRow[offset + 1];
                    row[offset + 2] = sourceRow[offset];
                    row[offset + 3] = sourceRow[offset + 3];
                }

                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, rowBytes);
            }
        }
        finally
        {
            target.UnlockBits(data);
        }
    }
}
