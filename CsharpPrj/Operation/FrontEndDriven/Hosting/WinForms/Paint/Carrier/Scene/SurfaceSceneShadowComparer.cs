#nullable enable

using System;
using System.Drawing;
using Card.Surface.Contract;
using Card.Surface.Contract.Scene;

namespace FrontEndDriven.WinForms.Paint.Carrier.Scene;

/// <summary>
/// 一次影子比对的结构事实（像素差，不含执行者叙述）。
/// </summary>
/// <param name="SampleCount">采样像素数（按步长抽样）。</param>
/// <param name="MaxChannelDelta">最大单通道差（0..255）。</param>
/// <param name="MeanDelta">平均单通道差。</param>
/// <param name="Detail">口径说明（采样步长 / 尺寸）。</param>
internal sealed record SurfaceSceneShadowReport(int SampleCount, int MaxChannelDelta, double MeanDelta, string Detail);

/// <summary>
/// 影子比对（**只比不换**）：新合成帧 vs 旧路径整窗图（同一尺寸、同一时刻）。
/// <para>为什么抽样：4K 全量逐像素比会拖慢上屏；步长抽样对「顺序错/大面积错位」足够敏感，
/// 而且结果确定（固定步长，不随机）。差异归因留给调用方日志，不在此猜测原因。</para>
/// </summary>
internal static class SurfaceSceneShadowComparer
{
    /// <summary>采样步长（像素；固定值，保证同输入同结论）。</summary>
    internal const int SampleStep = 7;

    /// <summary>比较两帧（尺寸不一致 ⇒ 直接给出尺寸差事实，不做缩放比对）。</summary>
    /// <param name="legacy">旧路径整窗图。</param>
    /// <param name="composed">新合成帧。</param>
    internal static SurfaceSceneShadowReport Compare(Bitmap? legacy, SurfaceRasterFrame? composed)
    {
        if (legacy is null || composed is null)
        {
            return new SurfaceSceneShadowReport(0, 0, 0d, "missing-frame");
        }

        var width = Math.Min(legacy.Width, composed.Width);
        var height = Math.Min(legacy.Height, composed.Height);
        if (width <= 0 || height <= 0)
        {
            return new SurfaceSceneShadowReport(0, 0, 0d, "zero-size");
        }

        var sizeNote = legacy.Width == composed.Width && legacy.Height == composed.Height
            ? "size-equal"
            : $"size-diff={legacy.Width}x{legacy.Height}/{composed.Width}x{composed.Height}";

        var pixels = composed.Pixels.Span;
        var stride = composed.StrideBytes;
        var samples = 0;
        long sum = 0;
        var max = 0;

        for (var y = 0; y < height; y += SampleStep)
        {
            for (var x = 0; x < width; x += SampleStep)
            {
                var sample = legacy.GetPixel(x, y);
                var offset = (y * stride) + (x * 4);
                var delta = Math.Abs(sample.R - pixels[offset]);
                delta = Math.Max(delta, Math.Abs(sample.G - pixels[offset + 1]));
                delta = Math.Max(delta, Math.Abs(sample.B - pixels[offset + 2]));
                delta = Math.Max(delta, Math.Abs(sample.A - pixels[offset + 3]));

                sum += delta;
                if (delta > max) max = delta;
                samples++;
            }
        }

        var mean = samples == 0 ? 0d : (double)sum / samples;
        return new SurfaceSceneShadowReport(
            samples, max, mean, $"step={SampleStep} {sizeNote}");
    }
}
