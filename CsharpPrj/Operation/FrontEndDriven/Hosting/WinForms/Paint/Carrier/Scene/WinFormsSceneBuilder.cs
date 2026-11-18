#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Card.Surface.Contract.Scene;
using Card.Surface.Contract.SurfaceField;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Hosting;

namespace FrontEndDriven.WinForms.Paint.Carrier.Scene;

/// <summary>
/// 帧快照 → <see cref="SurfaceScene"/>（**唯一翻译点**：像素来源 = 已烘卡面 + 页场）。
/// <para>为什么翻译快照而不是控件树：快照里的卡面已含材质/玻璃/描边那次合成；
/// 从控件树重建材质等于让载体自算玻璃（明令禁止）。控件树只决定几何与命中，不决定像素。</para>
/// <para>顺序真源 = 调用方给的 <c>cards</c>（由快照 <c>OrderedKeys</c> 派生）；本类不排序。</para>
/// </summary>
internal static class WinFormsSceneBuilder
{
    /// <summary>构建场景（失败 ⇒ null + 原因码进 <paramref name="warnings"/>）。</summary>
    /// <param name="snapshot">窗口帧快照。</param>
    /// <param name="cards">载体合成输入（键与快照一致；顺序即 Z 序）。</param>
    /// <param name="targetPx">整窗像素尺寸（视口）。</param>
    /// <param name="pageBase">页底色（不透明）。</param>
    /// <param name="warnings">原因码收集器。</param>
    /// <param name="controlOf">卡键 → 控件（用于收集文字；null ⇒ 不做文字入层）。</param>
    internal static SurfaceScene? Build(
        SurfaceFrameSnapshot? snapshot,
        IReadOnlyList<SurfaceComposedCard>? cards,
        Size targetPx,
        Color pageBase,
        List<string> warnings,
        Func<string, Control?>? controlOf = null)
    {
        if (snapshot is null || cards is null)
        {
            warnings.Add(SurfaceSceneCodes.SceneInvalid + ":snapshot-or-cards");
            return null;
        }

        if (targetPx.Width <= 0 || targetPx.Height <= 0)
        {
            warnings.Add(SurfaceSceneCodes.SceneInvalid + ":size");
            return null;
        }

        var background = BuildBackground(snapshot, targetPx, pageBase, warnings);
        var overrides = SurfaceSceneOverrides.FromEnvironment();
        var layers = new List<SurfaceLayer>(cards.Count);
        var z = 0;

        foreach (var card in cards)
        {
            if (!snapshot.Cards.TryGetValue(card.Key, out var face))
            {
                warnings.Add(SurfaceSceneCodes.SceneBuildIncomplete + ":face-missing@" + card.Key);
                continue;
            }

            if (face.Inherited || face.Face is null || face.Face.Width <= 0 || face.Face.Height <= 0)
            {
                warnings.Add(SurfaceSceneCodes.SceneBuildIncomplete + ":face-empty@" + card.Key);
                continue;
            }

            var expected = SurfaceFaceGeometry.ExpectedFaceSizeOfCard(
                face.FaceBoundsDip, face.Bounds, card.ClientSize, card.Scale);
            var fit = SurfaceFaceGeometry.FitOfFace(card.CardPx, face.Face.Size, expected);
            if (!fit.Matches)
            {
                // 与贴图门同一判据：面与当前几何不匹配 ⇒ 不产像素（宁缺不错位）。
                warnings.Add(SurfaceSceneCodes.SceneBuildIncomplete + ":face-stale@" + card.Key);
                continue;
            }

            var frame = SurfaceRasterFrames.FromBitmap(face.Face, out var code);
            if (frame is null)
            {
                warnings.Add(code + ":@" + card.Key);
                continue;
            }

            var rect = new SurfaceRectDip(fit.OuterPx.X, fit.OuterPx.Y, frame.Width, frame.Height);
            var clip = ClipOf(card, snapshot);

            if (Contains(overrides.GlassKeys, card.Key)
                && overrides.TryGlass(snapshot.Facts?.Glass.Spec, out var tintArgb, out var sigmaDip, out var threshold))
            {
                // 原生玻璃：用已烘面的 alpha 当遮罩（保留圆角/描边/阴影），RGB 换成「采样下层 + 着色」。
                layers.Add(new SurfaceLayer(
                    card.Key,
                    rect,
                    z++,
                    SurfaceMaterial.Opaque,
                    new GlassSurfaceContent(tintArgb, 1f, sigmaDip, frame, threshold),
                    SurfaceHitPolicy.None,
                    clip));
            }
            else
            {
                layers.Add(new SurfaceLayer(
                    card.Key,
                    rect,
                    z++,
                    SurfaceMaterial.Opaque,
                    new ExternalFrameSurfaceContent("face:" + card.Key, frame),
                    SurfaceHitPolicy.None,
                    clip));
            }

            if (Contains(overrides.TextKeys, card.Key) && controlOf is not null
                && controlOf(card.Key) is { } control)
            {
                var runs = WinFormsTextCollector.Collect(control, 1f, warnings);
                var glyphs = ShapeRuns(runs, warnings);
                if (glyphs.Count > 0)
                {
                    // 文字层用**卡矩形**（不是含 pad 的面矩形）：文本坐标相对控件客户区原点。
                    layers.Add(new SurfaceLayer(
                        card.Key + "#text",
                        new SurfaceRectDip(card.CardPx.X, card.CardPx.Y, card.CardPx.Width, card.CardPx.Height),
                        z++,
                        SurfaceMaterial.Opaque,
                        new TextSurfaceContent(glyphs),
                        SurfaceHitPolicy.None,
                        clip));
                }
            }
        }

        if (layers.Count == 0)
        {
            warnings.Add(SurfaceSceneCodes.SceneBuildIncomplete + ":no-layers");
            return null;
        }

        return new SurfaceScene(
            new SurfaceFieldViewport(0f, 0f, targetPx.Width, targetPx.Height, 96, 1f),
            background,
            layers,
            SceneVersion: z);
    }

    private static SurfaceBackground BuildBackground(
        SurfaceFrameSnapshot snapshot, Size targetPx, Color pageBase, List<string> warnings)
    {
        var argb = unchecked((int)0xFF000000) | (pageBase.R << 16) | (pageBase.G << 8) | pageBase.B;
        var pageField = snapshot.PageField;
        if (pageField is null || pageField.Width != targetPx.Width || pageField.Height != targetPx.Height)
        {
            if (pageField is not null)
            {
                warnings.Add(SurfaceSceneCodes.BackgroundTextureMismatch
                    + ":" + pageField.Width + "x" + pageField.Height + "/" + targetPx.Width + "x" + targetPx.Height);
            }

            return new SurfaceBackground(argb);
        }

        var texture = SurfaceRasterFrames.FromBitmap(pageField, out var code);
        if (texture is null)
        {
            warnings.Add(code + ":background");
            return new SurfaceBackground(argb);
        }

        return new SurfaceBackground(argb, texture);
    }

    private static IReadOnlyList<SurfaceTextGlyph> ShapeRuns(
        IReadOnlyList<SurfaceTextRun>? runs, List<string> warnings)
    {
        if (runs is null || runs.Count == 0) return Array.Empty<SurfaceTextGlyph>();

        var shaper = new Text.WinFormsTextShaper();
        var glyphs = new List<SurfaceTextGlyph>();
        foreach (var run in runs)
        {
            if (run is null || run.IsEmpty) continue;
            if (!Strategy.SurfaceHosting.SurfaceSceneCompositorFactory.TryLayoutText(
                    shaper, run, lineHeightPx: 0f, SurfaceTextAlignment.Near, scale: 1f,
                    out var shaped, out var code))
            {
                warnings.Add(code + ":layout");
                continue;
            }

            glyphs.AddRange(shaped);
        }

        return glyphs;
    }

    private static bool Contains(IReadOnlyCollection<string> keys, string key)
    {
        if (keys.Count == 0) return false;
        foreach (var candidate in keys)
        {
            // "*" = 全部卡（灰度试点免查卡键；仍可精确到单卡）。
            if (candidate == "*") return true;
            if (string.Equals(candidate, key, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static SurfaceRectDip? ClipOf(in SurfaceComposedCard card, SurfaceFrameSnapshot snapshot)
    {
        Rectangle? clip = card.ClipPx;
        if (snapshot.ClipBounds.TryGetValue(card.Key, out var clipDip))
        {
            var scale = card.Scale > 0f ? card.Scale : 1f;
            var clipPx = new Rectangle(
                (int)Math.Round(clipDip.X * scale),
                (int)Math.Round(clipDip.Y * scale),
                (int)Math.Round(clipDip.Width * scale),
                (int)Math.Round(clipDip.Height * scale));
            clip = clip is { } carrier ? Rectangle.Intersect(carrier, clipPx) : clipPx;
        }

        return clip is { } effective && effective.Width > 0 && effective.Height > 0
            ? new SurfaceRectDip(effective.X, effective.Y, effective.Width, effective.Height)
            : null;
    }
}
