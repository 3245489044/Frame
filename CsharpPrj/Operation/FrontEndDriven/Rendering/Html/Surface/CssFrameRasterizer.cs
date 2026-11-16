#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.SurfaceFrame;
using UiBackend;
using UiBackend.Css;

namespace FrontEndDriven.HtmlViewerBridge.Surface;

/// <summary>材质层投影产物（CSS 声明片段；不含光照/边框段）。</summary>
/// <param name="BackgroundColor">基底色（空串 = 无基底填充）。</param>
/// <param name="Backgrounds">背景层（多值合并用）。</param>
/// <param name="Attachments">背景附着（与 <paramref name="Backgrounds"/> 同序）。</param>
/// <param name="BackdropFilter">背板模糊声明（null = 无）。</param>
/// <param name="Skipped">未投影项（稳定码 + 明细；禁静默）。</param>
internal sealed record CssLayerProjection(
    string BackgroundColor,
    List<string> Backgrounds,
    List<string> Attachments,
    string? BackdropFilter,
    List<(string Kind, string Detail)> Skipped);

/// <summary>
/// 帧计划 → CSS 材质层声明（**执行器的 CSS 版**）：只翻译 Fill / Gradient / Blur 三类材质层。
/// <para>贴图/贴画/描边/高光仍由载体段投影（它们依赖资源与光照事实，不在当前计划参数面内）。</para>
/// </summary>
internal static class CssFrameRasterizer
{
    /// <summary>投影一面（HTML 无几何，只用 step 参数）。</summary>
    /// <param name="face">面计划。</param>
    /// <param name="glass">玻璃选层结论（BlurSigma 唯一真值；null ⇒ 用层声明值）。</param>
    public static CssLayerProjection Project(SurfaceFaceDrawPlan face, SurfaceGlassSpec? glass)
    {
        ArgumentNullException.ThrowIfNull(face);

        var backgrounds = new List<string>();
        var attachments = new List<string>();
        var skipped = new List<(string Kind, string Detail)>();
        var backgroundColor = string.Empty;
        var baseAssigned = false;
        string? backdropFilter = null;

        foreach (var step in face.Steps)
        {
            var p = step.Params;
            switch (step.Op)
            {
                case SurfaceDrawOp.Fill:
                {
                    if (p.Gradient is { Count: > 0 } gradient)
                    {
                        var stops = new GradientSpec(BuildStops(gradient));
                        backgrounds.Add(CssFunction.Call(
                            "linear-gradient",
                            $"{CssValue.Deg(p.AngleDeg ?? 180f)}deg",
                            CssSurfaceProjector.GradientStopsCss(stops)));
                        attachments.Add("scroll");
                        if (!baseAssigned)
                        {
                            backgroundColor = SurfaceColor.ToCssHexCompact(gradient[0].Argb);
                            baseAssigned = true;
                        }

                        break;
                    }

                    if (p.ColorArgb is not { } argb) break;
                    var fillColor = SurfaceColor.ToCssHexCompact(argb);
                    if (!baseAssigned)
                    {
                        backgroundColor = fillColor;
                        baseAssigned = true;
                        break;
                    }

                    backgrounds.Add(CssFunction.Call("linear-gradient", fillColor, fillColor));
                    attachments.Add("scroll");
                    break;
                }

                case SurfaceDrawOp.Blur:
                {
                    // 兑现已由规格对账（SurfaceGlassSpec.ForDelivery）：本处只读结论，
                    // 禁再用 EmitsBackdrop / sigma==0 反推「载体能不能出玻璃」（那会让规格与渲染各判一次）。
                    var sigma = glass is { } spec ? spec.BlurSigma : p.BlurSigmaDip ?? 0f;
                    if (sigma > 0f)
                    {
                        backdropFilter = CssFunction.Call("blur", CssValue.Px(sigma));
                    }
                    else
                    {
                        var detail = (p.BlurSigmaDip ?? 0f).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                        skipped.Add(("backdrop-optics-degraded", detail));
                    }

                    break;
                }
            }
        }

        return new CssLayerProjection(backgroundColor, backgrounds, attachments, backdropFilter, skipped);
    }

    private static List<GradientStop> BuildStops(IReadOnlyList<SurfaceGradientStop> stops)
    {
        var built = new List<GradientStop>(stops.Count);
        for (var i = 0; i < stops.Count; i++)
        {
            built.Add(new GradientStop(stops[i].Argb, stops[i].Offset, true));
        }

        return built;
    }
}
