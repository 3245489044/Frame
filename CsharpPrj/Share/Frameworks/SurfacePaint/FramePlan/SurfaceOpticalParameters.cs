#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.SurfaceFrame;

namespace Share.SurfacePaint.FramePlan;

/// <summary>
/// GDI/CSS 执行器共享的光学参数归一结果。
/// 这里只做与载体无关的颜色 alpha、色标排序和位置收敛；角度方向、模糊实现仍由各载体解释。
/// </summary>
public sealed record SurfaceOpticalParameters(
    float Opacity,
    int? ColorArgb,
    IReadOnlyList<SurfaceGradientStop>? Gradient)
{
    /// <summary>从已校验的绘制 step 归一参数；不回读材质或平台能力。</summary>
    public static SurfaceOpticalParameters Normalize(SurfaceDrawStep step)
    {
        ArgumentNullException.ThrowIfNull(step);

        var p = step.Params;
        var color = p.ColorArgb is { } argb ? (int?)WithOpacity(argb, step.Opacity) : null;
        IReadOnlyList<SurfaceGradientStop>? gradient = null;
        if (p.Gradient is { Count: > 0 } stops)
        {
            var ordered = new List<SurfaceGradientStop>(stops.Count);
            for (var i = 0; i < stops.Count; i++)
            {
                var stop = stops[i];
                ordered.Add(stop with
                {
                    Offset = Math.Clamp(stop.Offset, 0f, 1f),
                    Argb = WithOpacity(stop.Argb, step.Opacity),
                });
            }

            ordered.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
            gradient = ordered;
        }

        return new SurfaceOpticalParameters(step.Opacity, color, gradient);
    }

    /// <summary>把整步不透明度乘入 ARGB 的 alpha 通道（四舍五入，保持 RGB 不变）。</summary>
    public int ApplyOpacity(int argb) => NormalizeColor(argb, Opacity);

    /// <summary>把整步不透明度乘入 ARGB 的 alpha 通道（四舍五入，保持 RGB 不变）。</summary>
    public static int NormalizeColor(int argb, float opacity) => WithOpacity(argb, opacity);

    private static int WithOpacity(int argb, float opacity)
    {
        var alpha = (argb >> 24) & 0xFF;
        var scaled = (int)Math.Round(alpha * Math.Clamp(opacity, 0f, 1f));
        return (scaled << 24) | (argb & 0x00FFFFFF);
    }
}
