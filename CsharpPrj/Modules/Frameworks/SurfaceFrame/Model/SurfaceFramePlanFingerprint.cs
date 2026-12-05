#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 帧计划指纹（**唯一计算点**）：规范序 + <see cref="CultureInfo.InvariantCulture"/> 数值格式 + SHA256。
/// <para>用途：合成必要性判定（同一计划 ⇒ 同一指纹）；不得在别处再算一份帧键。</para>
/// </summary>
public static class SurfaceFramePlanFingerprint
{
    /// <summary>计算指纹（十六进制大写）。</summary>
    /// <param name="carrier">载体 id。</param>
    /// <param name="view">视图键。</param>
    /// <param name="viewport">视口（DIP）。</param>
    /// <param name="pageField">页场计划。</param>
    /// <param name="faces">逐面计划（保持绘制序）。</param>
    /// <param name="issues">帧级问题。</param>
    public static string Compute(
        string carrier,
        string view,
        SurfaceDipSize viewport,
        SurfacePageFieldPlan pageField,
        IReadOnlyList<SurfaceFaceDrawPlan> faces,
        IReadOnlyList<SurfaceFrameIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(pageField);
        ArgumentNullException.ThrowIfNull(faces);
        ArgumentNullException.ThrowIfNull(issues);

        var builder = new StringBuilder(1024);
        builder.Append("frame|").Append(Text(carrier)).Append('|').Append(Text(view)).Append('|')
            .Append(Number(viewport.Width)).Append('x').Append(Number(viewport.Height)).Append('\n');

        builder.Append("page|").Append(pageField.ClearArgb?.ToString(CultureInfo.InvariantCulture) ?? "-")
            .Append('|').Append(Text(pageField.Reason)).Append('\n');
        AppendSteps(builder, pageField.Steps);

        for (var i = 0; i < faces.Count; i++)
        {
            var face = faces[i];
            builder.Append("face").Append(i.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(Text(face.Slot)).Append('|').Append(Text(face.CardKey)).Append('|')
                .Append(Rect(face.BoundsDip)).Append('|').Append(Rect(face.ClipDip)).Append('|')
                .Append(Number(face.RadiusDip)).Append('|')
                .Append(face.Depth.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(face.IsGlass ? '1' : '0').Append('|')
                .Append(Text(face.BackdropKey)).Append('|').Append(Text(face.Reason)).Append('\n');
            AppendSteps(builder, face.Steps);
        }

        // 问题按码/主体/明细排序后再入指纹：诊断顺序不改变像素语义。
        var ordered = new List<SurfaceFrameIssue>(issues);
        ordered.Sort(static (a, b) =>
        {
            var byCode = string.CompareOrdinal(a.Code, b.Code);
            if (byCode != 0) return byCode;
            var bySubject = string.CompareOrdinal(a.Subject ?? string.Empty, b.Subject ?? string.Empty);
            return bySubject != 0 ? bySubject : string.CompareOrdinal(a.Detail, b.Detail);
        });
        for (var i = 0; i < ordered.Count; i++)
        {
            builder.Append("issue").Append(i.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(Text(ordered[i].Code)).Append('|').Append(Text(ordered[i].Subject)).Append('|')
                .Append(Text(ordered[i].Detail)).Append('\n');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash);
    }

    private static void AppendSteps(StringBuilder builder, IReadOnlyList<SurfaceDrawStep> steps)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var p = step.Params;
            builder.Append("step").Append(i.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(SurfaceDrawOpVocabulary.CanonicalName(step.Op)).Append('|')
                .Append(Text(step.LayerId)).Append('|')
                .Append(Number(step.Opacity)).Append('|')
                .Append(Optional(p.ColorArgb?.ToString(CultureInfo.InvariantCulture))).Append('|')
                .Append(Optional(NumberOrNull(p.WidthDip))).Append('|')
                .Append(Optional(NumberOrNull(p.RadiusDip))).Append('|')
                .Append(Optional(NumberOrNull(p.BlurSigmaDip))).Append('|')
                .Append(Optional(NumberOrNull(p.OffsetXDip))).Append('|')
                .Append(Optional(NumberOrNull(p.OffsetYDip))).Append('|')
                .Append(Optional(p.SpreadDip is { } spread ? Number(spread) : null)).Append('|')
                .Append(Optional(p.Strength is { } strength ? Number(strength) : null)).Append('|')
                .Append(p.AngleDeg is { } angle ? Number(angle) : "-").Append('|')
                .Append(Text(p.Mode)).Append('|').Append(Text(p.AssetKey)).Append('|').Append(Text(p.Sides)).Append('|')
                .Append(Gradient(p.Gradient));
            // 默认 Frame 归属省略，保持既有计划指纹；非默认出口必须参与缓存键，防止 HTML 复用错误投影。
            if (step.ProjectionOwner != SurfaceProjectionOwner.Frame)
                builder.Append("|owner=").Append(((int)step.ProjectionOwner).ToString(CultureInfo.InvariantCulture));
            builder.Append('\n');
        }
    }

    private static string Rect(SurfaceDipRect rect)
        => Number(rect.X) + "," + Number(rect.Y) + "," + Number(rect.Width) + "," + Number(rect.Height);

    private static string Gradient(IReadOnlyList<SurfaceGradientStop>? stops)
    {
        if (stops is null || stops.Count == 0) return "-";
        var sorted = new List<SurfaceGradientStop>(stops);
        sorted.Sort(static (a, b) =>
        {
            var byOffset = a.Offset.CompareTo(b.Offset);
            return byOffset != 0 ? byOffset : a.Argb.CompareTo(b.Argb);
        });

        var builder = new StringBuilder();
        for (var i = 0; i < sorted.Count; i++)
        {
            if (i > 0) builder.Append(';');
            builder.Append(Number(sorted[i].Offset)).Append(':')
                .Append(sorted[i].Argb.ToString(CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static string NumberOrNull(float? value) => value is { } actual ? Number(actual) : "-";

    private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Optional(string? value) => string.IsNullOrEmpty(value) || value == "-" ? "-" : value;

    private static string Text(string? value)
    {
        var actual = value ?? string.Empty;
        return actual.Length == 0 ? "-" : actual.Replace('\n', ' ').Replace('\r', ' ');
    }
}
