#nullable enable

using System;
using System.IO;
using Card.Surface.Contract;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>
/// 光栅帧 → CSS 背景图（**载体上传步骤**）：把引擎/CPU 合成出的 RGBA 帧编码成 BMP data URI。
/// <para>为什么是 BMP：CSS 背景只接受编码后的图片，浏览器对 <c>image/bmp</c> 支持稳定；
/// 本适配只用 BCL 写 24 位 BMP（无第三方编码器、无 System.Drawing），并在编码时把 alpha
/// 按调用方给的底色压平（BMP 24 位不承载逐像素 alpha）。</para>
/// <para>只做上传，不重算像素；颜色/几何仍以帧为准。</para>
/// </summary>
internal static class SurfaceRasterFrameCss
{
    private const string BmpMimePrefix = "data:image/bmp;base64,";

    /// <summary>编码为 CSS <c>background-image</c> 可直接使用的 data URI（RGBA 按底色压平）。</summary>
    /// <param name="frame">光栅帧（sRGB RGBA8）。</param>
    /// <param name="flattenArgb">压平用的不透明底色（0xAARRGGBB；alpha 被忽略，按 255 处理）。</param>
    public static string ToBackgroundImageUrl(SurfaceRasterFrame frame, int flattenArgb)
        => BmpMimePrefix + Convert.ToBase64String(EncodeBmp(frame, flattenArgb));

    /// <summary>编码 24 位 BMP（bottom-up、BGR、行 4 字节对齐）。</summary>
    /// <param name="frame">光栅帧（sRGB RGBA8）。</param>
    /// <param name="flattenArgb">压平底色（0xAARRGGBB；alpha 忽略）。</param>
    public static byte[] EncodeBmp(SurfaceRasterFrame frame, int flattenArgb)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Format != SurfaceRasterFormat.SrgbRgba8)
        {
            throw new NotSupportedException(
                "surface-raster-frame:format-unsupported:" + frame.Format + "（CSS 载体只接受 SrgbRgba8）");
        }

        var width = frame.Width;
        var height = frame.Height;
        var rowBytes = (width * 3 + 3) / 4 * 4;
        var imageSize = rowBytes * height;
        var fileSize = 14 + 40 + imageSize;

        var bytes = new byte[fileSize];
        using var stream = new MemoryStream(bytes, writable: true);
        using var writer = new BinaryWriter(stream);

        // BITMAPFILEHEADER
        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write(fileSize);
        writer.Write(0); // reserved
        writer.Write(14 + 40); // pixel data offset

        // BITMAPINFOHEADER
        writer.Write(40);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1); // planes
        writer.Write((short)24); // bpp
        writer.Write(0); // BI_RGB
        writer.Write(imageSize);
        writer.Write(2835); // 72 DPI
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);

        var bgB = flattenArgb & 0xFF;
        var bgG = (flattenArgb >> 8) & 0xFF;
        var bgR = (flattenArgb >> 16) & 0xFF;
        var pixels = frame.Pixels.Span;
        var stride = frame.StrideBytes;

        for (var y = height - 1; y >= 0; y--)
        {
            var rowStart = y * stride;
            for (var x = 0; x < width; x++)
            {
                var offset = rowStart + x * 4;
                var alpha = pixels[offset + 3];
                var b = Flatten(pixels[offset + 2], bgB, alpha);
                var g = Flatten(pixels[offset + 1], bgG, alpha);
                var r = Flatten(pixels[offset], bgR, alpha);
                writer.Write((byte)b);
                writer.Write((byte)g);
                writer.Write((byte)r);
            }

            for (var pad = width * 3; pad < rowBytes; pad++) writer.Write((byte)0);
        }

        writer.Flush();
        return bytes;
    }

    private static int Flatten(int src, int background, int alpha)
        => (src * alpha + background * (255 - alpha) + 127) / 255;
}
