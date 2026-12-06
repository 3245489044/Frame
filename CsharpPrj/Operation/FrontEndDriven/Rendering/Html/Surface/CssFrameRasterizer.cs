#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.SurfaceFrame;
using Share.SurfacePaint.FramePlan;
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
/// 帧计划 → CSS 材质层声明（**执行器的 CSS 版**）。
/// <para>Fill/Gradient/Blur 直接翻译；Tint/Overlay/Image 按计划级降级链兑现；
/// Stroke/InnerShadow/OuterShadow 委派给 BorderSpec 段；未知算子显式记 <c>op-untranslated</c>（禁静默丢步）。</para>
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

        SurfaceFrameRasterKernel.Run(
            face,
            (step, code) => skipped.Add((code, step.LayerId)),
            ProjectStep,
            (step, code) =>
            {
                // Border 由 BorderSpec 正常执行，不记 skipped；Texture 委派保留资产审计。
                if (SurfaceStepRouter.Route(step) == SurfaceStepRoute.DelegateTexture)
                    skipped.Add((code, SurfaceDrawOpVocabulary.CanonicalName(step.Op)));
            });

        bool ProjectStep(SurfaceDrawStep step)
        {
            var p = step.Params;
            var optics = SurfaceOpticalParameters.Normalize(step);
            var projected = true;
            switch (step.Op)
            {
                case SurfaceDrawOp.Fill:
                {
                    if (optics.Gradient is { Count: > 0 } gradient)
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

                    if (optics.ColorArgb is not { } argb)
                    {
                        projected = false;
                        break;
                    }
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
                        projected = false;
                    }

                    break;
                }

                case SurfaceDrawOp.Tint:
                {
                    // 计划级降级链 Blur→Tint：背板不可用时以染色叠加兑现（保留 alpha），不再落 untranslated。
                    if (optics.ColorArgb is not { } tintArgb)
                    {
                        skipped.Add(("tint-degraded", "no-color"));
                        projected = false;
                        break;
                    }

                    var tint = SurfaceColor.ToCssHexCompact(tintArgb);
                    backgrounds.Add(CssFunction.Call("linear-gradient", tint, tint));
                    attachments.Add("scroll");
                    break;
                }

                case SurfaceDrawOp.Overlay:
                {
                    // Image→Overlay 的降级落点：不透明覆盖用底色兑现；无颜色 ⇒ 显式降级原因。
                    if (optics.ColorArgb is not { } overlayArgb)
                    {
                        skipped.Add(("overlay-degraded", "no-color"));
                        projected = false;
                        break;
                    }

                    var overlay = SurfaceColor.ToCssHexCompact(overlayArgb);
                    if (!baseAssigned)
                    {
                        backgroundColor = overlay;
                        baseAssigned = true;
                    }
                    else
                    {
                        backgrounds.Add(CssFunction.Call("linear-gradient", overlay, overlay));
                        attachments.Add("scroll");
                    }

                    break;
                }

                case SurfaceDrawOp.Image:
                {
                    // 位图/纹理：有资源键才可投影；缺失是声明事实，显式记账而不是当成「未翻译」。
                    if (string.IsNullOrWhiteSpace(p.AssetKey))
                    {
                        skipped.Add(("image-degraded", "no-asset"));
                        projected = false;
                        break;
                    }

                    backgrounds.Add(CssFunction.Call("url", $"\"{p.AssetKey}\""));
                    attachments.Add("scroll");
                    break;
                }

                case SurfaceDrawOp.Stroke:
                case SurfaceDrawOp.InnerShadow:
                case SurfaceDrawOp.OuterShadow:
                    // 这三类由 BorderSpec 段（CssSurfaceProjector）另行投影，属委派而非未翻译。
                    skipped.Add(("op-delegated-border", SurfaceDrawOpVocabulary.CanonicalName(step.Op)));
                    break;

                default:
                    // 未来新增算子不得静默丢步：未翻译项必须留痕（与 GDI 执行器同一条约定）。
                    skipped.Add(("op-untranslated", SurfaceDrawOpVocabulary.CanonicalName(step.Op)));
                    projected = false;
                    break;
            }

            return projected;
        }

        return new CssLayerProjection(backgroundColor, backgrounds, attachments, backdropFilter, skipped);
    }

    private static List<GradientStop> BuildStops(IReadOnlyList<SurfaceGradientStop> stops)
    {
        var built = new List<GradientStop>(stops.Count);
        for (var i = 0; i < stops.Count; i++)
            built.Add(new GradientStop(stops[i].Argb, stops[i].Offset, true));

        return built;
    }
}
