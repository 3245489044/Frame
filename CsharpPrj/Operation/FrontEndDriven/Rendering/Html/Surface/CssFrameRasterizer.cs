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
/// <para>σ 只读计划参数 <see cref="SurfaceDrawParams.BlurSigmaDip"/>（唯一真值）：计划由
/// <c>SurfaceFramePlanRequestFactory</c> 经 <c>SurfaceBlurSigma.ResolveDip</c> 装配，
/// 执行器不得再回读 <c>SurfaceGlassSpec.BlurSigma</c>（那会形成第二真值）。</para>
/// </summary>
internal static class CssFrameRasterizer
{
    /// <summary>投影一面（HTML 无几何，只用 step 参数）。</summary>
    /// <param name="face">面计划。</param>
    public static CssLayerProjection Project(SurfaceFaceDrawPlan face)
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
                    var sigma = p.BlurSigmaDip ?? 0f;
                    if (sigma > 0f)
                    {
                        backdropFilter = CssFunction.Call("blur", CssValue.Px(sigma));
                    }
                    else
                    {
                        skipped.Add(("backdrop-optics-degraded", "0"));
                    }

                    break;
                }

                default:
                    // 执行器不认识的算子不得静默丢步：未翻译项必须留痕（与 GDI 执行器同一条约定）。
                    skipped.Add(("op-untranslated", SurfaceDrawOpVocabulary.CanonicalName(step.Op)));
                    break;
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
