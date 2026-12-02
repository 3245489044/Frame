#nullable enable

using System;
using System.Drawing;
using System.Globalization;
using System.Text;
using UiBackend;

namespace Share.SurfacePaint.Blur;

/// <summary>
/// 模糊缓存键的**唯一规范化实现**：每字段长度前缀拼接，分隔符永不与值冲突。
/// <para>键面 = 窗口 + 材质 + 读取口径 + 有效 σ + 窗口 DPI + 区域像素 + 背板（种类/版本/内容态/原点/DPI）+ 配方档。
/// **不含控件身份/状态**，故同窗口同材质同区域的不同控件收敛到同一键、共享一次模糊。</para>
/// </summary>
internal static class SurfaceBlurCacheKey
{
    /// <summary>构造完整键；<paramref name="includeBackdropVersion"/> = false 时省略背板版本（节流用的稳定键）。</summary>
    /// <param name="request">模糊请求。</param>
    /// <param name="effectiveSigmaDip">生效 σ（DIP）。</param>
    /// <param name="effectiveSigmaPixels">生效 σ（像素）。</param>
    /// <param name="recipe">预算配方。</param>
    /// <param name="includeBackdropVersion">是否把背板版本计入键。</param>
    public static string Build(
        in SurfaceBlurRequest request,
        float effectiveSigmaDip,
        float effectiveSigmaPixels,
        in SurfaceBlurRecipeValues recipe,
        bool includeBackdropVersion)
    {
        var window = request.Window;
        var space = SurfaceRasterSpace.AtDpi(window.Dpi);
        var region = space.Rect(new RectangleF(
            request.Region.X, request.Region.Y, request.Region.W, request.Region.H));

        var builder = new StringBuilder(256);
        Append(builder, "win.id", window.WindowId);
        Append(builder, "win.dpi", Int(window.Dpi));
        Append(builder, "win.w", Int(window.WidthPx));
        Append(builder, "win.h", Int(window.HeightPx));
        Append(builder, "win.quality", window.Quality);
        Append(builder, "win.geom", window.GeometryRevision.ToString(CultureInfo.InvariantCulture));

        Append(builder, "material", request.MaterialId);
        Append(builder, "read", Int((int)request.Read));

        Append(builder, "sigma.dip", Float(effectiveSigmaDip));
        Append(builder, "sigma.px", Float(effectiveSigmaPixels));

        // 区域只取像素矩形：两条 DIP 路径若映射到同一像素盒，模糊输入逐像素相同，应共享一次计算。
        Append(builder, "region.px", Int(region.X) + "," + Int(region.Y) + ","
            + Int(region.Width) + "," + Int(region.Height));

        var backdrop = request.Backdrop;
        Append(builder, "backdrop.kind", backdrop.Kind.ToString());
        if (includeBackdropVersion)
        {
            Append(builder, "backdrop.version", backdrop.Version.ToString(CultureInfo.InvariantCulture));
        }

        Append(builder, "backdrop.content", backdrop.Content.ToString());
        Append(builder, "backdrop.origin", Float(backdrop.OriginXDip) + "," + Float(backdrop.OriginYDip));
        Append(builder, "backdrop.dpi", Int(backdrop.Dpi));

        Append(builder, "recipe.divisor", Int(recipe.DownsampleDivisor));
        Append(builder, "recipe.taps", Int(recipe.TapCount));
        Append(builder, "recipe.step", Float(recipe.StepTexels));
        Append(builder, "recipe.interval", Int(recipe.MinIntervalMs));

        return builder.ToString();
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Float(float value)
        => float.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);

    private static void Append(StringBuilder builder, string name, string? value)
    {
        if (builder.Length > 0) builder.Append('|');
        builder.Append(name).Append('=');
        if (value is null)
        {
            // null 与空串必须可区分（否则「未声明」会与「声明为空」碰撞）。
            builder.Append("-1");
            return;
        }

        builder.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
    }
}
