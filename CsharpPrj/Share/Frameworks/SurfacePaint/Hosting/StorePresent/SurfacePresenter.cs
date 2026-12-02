#nullable enable

using System;
using System.Drawing;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// <see cref="ISurfacePresenter"/> 的唯一实现：整窗 / 控件块 / 叠加层三个场景共用
/// 一次尺寸校验、一次矩形求交、一次异常收敛。
/// <para>
/// 为什么只有一个实现：三者写的是同一张复合图的三个切片，差别只有"源矩形/目标矩形"；
/// 各自维护一份剪裁与失败出口会漂移（历史上三处的越界处理就不一致）。
/// </para>
/// <para>
/// **禁止在本类做等比/信箱/重采样缩放**：贴图必须 1:1 像素精确（源与目标等宽高）。
/// 设计画布与客户区不一致时的居中留边由布局基准完成（<c>DesignCanvasLayout</c> + <c>HostBasisSystem</c>），
/// 使合成图本身已经是「留边后的客户区像素」；在呈现层再缩放会二次插值、并让卡片几何与文字错位。
/// </para>
/// <para>
/// **未来若增加像素抓取**：必须以客户区**设备像素**抓取并保存原生 PNG（宽高 = clientPx、缩放比 = 1.000），
/// 旁注记录 <c>clientPx/clientDip/dpi/scale</c>；禁止对抓取结果做 <c>DrawImage</c> 缩放，
/// 且不得把渲染质量预算（<c>SurfaceFrameBudget.MaxPixels</c>）当作抓取预算。当前无截图路径，本条只作约束。
/// </para>
/// </summary>
public sealed class SurfaceCompositePresenter : ISurfacePresenter
{
    /// <summary>无状态单例（剪裁只依赖入参）。</summary>
    public static readonly SurfaceCompositePresenter Instance = new();

    private SurfaceCompositePresenter() { }

    /// <inheritdoc />
    public bool TryPresentWindow(Graphics graphics, Bitmap composite, Size client, out string reason)
    {
        if (!IsUsable(graphics, composite, out reason)) return false;

        var source = new Rectangle(Point.Empty, composite.Size);
        var destination = new Rectangle(Point.Empty, client);
        return Blit(graphics, composite, source, destination, new Rectangle(Point.Empty, client), "window", out reason);
    }

    /// <inheritdoc />
    public bool TryPresentRegion(
        Graphics graphics, Bitmap composite, Rectangle source, Rectangle destination, Size client, out string reason)
    {
        if (!IsUsable(graphics, composite, out reason)) return false;

        return Blit(graphics, composite, source, destination, new Rectangle(Point.Empty, client), "region", out reason);
    }

    /// <inheritdoc />
    public bool TryPresentOverlay(Graphics graphics, Bitmap overlay, Size target, out string reason)
    {
        if (!IsUsable(graphics, overlay, out reason)) return false;

        // 叠加层与目标必须同尺寸：不同尺寸意味着求值视口与当前合成图不是同一代，
        // 直接拒绝（调用方保留已烘面），不做缩放/裁剪的"看起来能用"。
        if (overlay.Width != target.Width || overlay.Height != target.Height)
        {
            reason = "present-overlay-size-mismatch";
            return false;
        }

        var rect = new Rectangle(Point.Empty, target);
        return Blit(graphics, overlay, rect, rect, rect, "overlay", out reason);
    }

    /// <summary>入参可用性（三个场景同一套判据，失败码带场景前缀）。</summary>
    private static bool IsUsable(Graphics? graphics, Bitmap? source, out string reason)
    {
        if (graphics is null)
        {
            reason = "present-graphics-missing";
            return false;
        }

        if (source is null || source.Width <= 0 || source.Height <= 0)
        {
            reason = "present-source-missing";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>
    /// 唯一落笔体：源矩形裁到源图、目标矩形裁到 <paramref name="clip"/>，两侧按同一偏移收缩后
    /// 取等宽高，再用无缩放贴图（像素逐位不变）。
    /// </summary>
    /// <param name="graphics">目标绘制面。</param>
    /// <param name="source">源位图。</param>
    /// <param name="sourceRect">源矩形（可越界）。</param>
    /// <param name="destinationRect">目标矩形。</param>
    /// <param name="clip">剪裁上限（客户区/目标区，客户区原点）。</param>
    /// <param name="stage">场景标签（失败码前缀）。</param>
    /// <param name="reason">失败原因（成功为空）。</param>
    private static bool Blit(
        Graphics graphics,
        Bitmap source,
        Rectangle sourceRect,
        Rectangle destinationRect,
        Rectangle clip,
        string stage,
        out string reason)
    {
        reason = string.Empty;

        var sourceBounds = new Rectangle(Point.Empty, source.Size);
        var clippedSource = Rectangle.Intersect(sourceRect, sourceBounds);
        if (clippedSource.Width <= 0 || clippedSource.Height <= 0)
        {
            reason = "present-clipped-empty:" + stage;
            return false;
        }

        // 源侧被裁掉多少，目标就同步平移多少（源坐标 s 映射到 dest 的 s - sourceRect + destinationRect）。
        var shiftedDestination = new Rectangle(
            destinationRect.X + (clippedSource.X - sourceRect.X),
            destinationRect.Y + (clippedSource.Y - sourceRect.Y),
            clippedSource.Width,
            clippedSource.Height);
        var clippedDestination = Rectangle.Intersect(shiftedDestination, clip);
        if (clippedDestination.Width <= 0 || clippedDestination.Height <= 0)
        {
            reason = "present-clipped-empty:" + stage;
            return false;
        }

        // 目标侧再被裁掉多少，源侧按同量回缩；最终两侧等宽高。
        var finalSource = new Rectangle(
            clippedSource.X + (clippedDestination.X - shiftedDestination.X),
            clippedSource.Y + (clippedDestination.Y - shiftedDestination.Y),
            clippedDestination.Width,
            clippedDestination.Height);
        finalSource = Rectangle.Intersect(finalSource, sourceBounds);
        var width = Math.Min(finalSource.Width, clippedDestination.Width);
        var height = Math.Min(finalSource.Height, clippedDestination.Height);
        if (width <= 0 || height <= 0)
        {
            reason = "present-clipped-empty:" + stage;
            return false;
        }

        var sourcePart = new Rectangle(finalSource.X, finalSource.Y, width, height);
        var destinationPart = new Rectangle(clippedDestination.X, clippedDestination.Y, width, height);
        try
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            // 等尺寸贴图（既有控件块路径同一条 API）：不缩放 ⇒ 不进入插值重采样。
            graphics.DrawImage(source, destinationPart, sourcePart, GraphicsUnit.Pixel);
            var elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000d
                            / System.Diagnostics.Stopwatch.Frequency;
            var bytes = 4L * width * height;
            if (string.Equals(stage, "window", StringComparison.Ordinal))
                SurfaceFrameStageAccount.RecordPresentWindow(elapsedMs, bytes);
            else if (string.Equals(stage, "region", StringComparison.Ordinal))
                SurfaceFrameStageAccount.RecordPresentRegion(elapsedMs, bytes);
            return true;
        }
        catch (Exception ex)
        {
            reason = "present-failed:" + stage + ":" + ex.GetType().Name;
            return false;
        }
    }
}
