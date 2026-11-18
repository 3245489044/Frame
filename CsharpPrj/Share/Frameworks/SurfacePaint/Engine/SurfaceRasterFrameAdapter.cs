#nullable enable

using System;
using Card.Surface.Contract;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 引擎帧 ↔ 表面光栅帧契约的**唯一适配点**（两向）。
/// <para>引擎帧（<see cref="EngineSurfaceFrame"/>）是跨 ALC 的像素交付物（直通 RGBA、可带行步长）；
/// <see cref="SurfaceRasterFrame"/> 是载体无关的合成/上传契约。两者语义相同，只在归属与长度校验上不同。</para>
/// <para>不在这里做通道序转换（RGBA→BGRA）或预乘：那属于具体载体上传步骤。</para>
/// </summary>
public static class SurfaceRasterFrameAdapter
{
    /// <summary>引擎帧 → 光栅帧（零拷贝：直接引用引擎帧的缓冲，所有权仍归引擎帧）。</summary>
    /// <param name="frame">引擎返回帧（像素已从共享内存取出）。</param>
    public static SurfaceRasterFrame FromEngine(EngineSurfaceFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!frame.HasPixels)
            throw new ArgumentException("engine-frame:no-pixels（引擎帧没有像素）", nameof(frame));

        var stride = frame.Stride > 0 ? frame.Stride : frame.Width * 4;
        var required = checked(stride * frame.Height);
        if (frame.Rgba.Length < required)
            throw new ArgumentException(
                $"engine-frame:pixels-truncated（需要 {required} 字节，实际 {frame.Rgba.Length}）", nameof(frame));

        return new SurfaceRasterFrame(
            frame.Width, frame.Height, stride, SurfaceRasterFormat.SrgbRgba8,
            frame.Rgba.AsMemory(0, required));
    }

    /// <summary>光栅帧 → 引擎帧（**复制**：引擎帧持有可释放的独立缓冲，不与生产者共享生命周期）。</summary>
    /// <param name="frame">光栅帧（sRGB RGBA8）。</param>
    /// <param name="frameToken">帧内容令牌（调用方唯一来源）。</param>
    /// <param name="lightToken">光照令牌。</param>
    /// <param name="gpuMs">引擎侧计时（无引擎参与时传 0）。</param>
    /// <param name="readbackMs">回读计时（无引擎参与时传 0）。</param>
    public static EngineSurfaceFrame ToEngine(
        SurfaceRasterFrame frame, string frameToken, string lightToken,
        double gpuMs = 0d, double readbackMs = 0d)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(frameToken);
        ArgumentNullException.ThrowIfNull(lightToken);

        if (frame.Format != SurfaceRasterFormat.SrgbRgba8)
        {
            throw new NotSupportedException(
                "surface-raster-frame:format-unsupported:" + frame.Format + "（引擎帧只承载 sRGB RGBA8 直序）");
        }

        var length = checked(frame.StrideBytes * frame.Height);
        var pixels = new byte[length];
        frame.Pixels.Span.Slice(0, length).CopyTo(pixels);

        return new EngineSurfaceFrame(
            frame.Width, frame.Height, frame.StrideBytes, pixels,
            frameToken, lightToken, gpuMs, readbackMs, string.Empty);
    }
}
