#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 状态墨（hover / press）的**唯一落笔实现**：整窗合成与叶子切片共用。
/// <para>为什么必须一处：两处各写一份像素公式，同一状态就会出现两种色差；
/// 色值来自 <see cref="Share.Conversation.Rendering.Surface.VisualStateInk"/>，本类只管混色。</para>
/// </summary>
public static class SurfaceStateInkPainter
{
    /// <summary>
    /// 按位图自带的 alpha 遮罩混入墨色：只改 RGB，A 不变；A=0 的像素不落墨（圆角/阴影自然保留）。
    /// </summary>
    /// <param name="bitmap">目标位图（32bppArgb）。</param>
    /// <param name="tint">墨色（A=0 ⇒ 不绘制）。</param>
    public static void Apply(Bitmap bitmap, Color tint)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (tint.A == 0 || bitmap.Width <= 0 || bitmap.Height <= 0) return;

        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = Math.Abs(data.Stride) * data.Height;
            var buffer = new byte[bytes];
            Marshal.Copy(data.Scan0, buffer, 0, bytes);

            var inkAlpha = tint.A;
            var remain = 255 - inkAlpha;
            var tr = tint.R;
            var tg = tint.G;
            var tb = tint.B;

            for (var y = 0; y < data.Height; y++)
            {
                var row = y * data.Stride;
                for (var x = 0; x < data.Width; x++)
                {
                    var offset = row + x * 4;
                    if (buffer[offset + 3] == 0) continue; // 卡面外（透明）不落墨

                    buffer[offset] = (byte)((buffer[offset] * remain + tb * inkAlpha) / 255);
                    buffer[offset + 1] = (byte)((buffer[offset + 1] * remain + tg * inkAlpha) / 255);
                    buffer[offset + 2] = (byte)((buffer[offset + 2] * remain + tr * inkAlpha) / 255);
                }
            }

            Marshal.Copy(buffer, 0, data.Scan0, bytes);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
