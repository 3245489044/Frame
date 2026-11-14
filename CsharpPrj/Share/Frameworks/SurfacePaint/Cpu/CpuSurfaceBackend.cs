#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Cpu;

/// <summary>
/// CPU 渲染后端（GDI+ 离屏）：**始终可用**的兜底后端。
/// <para>消费 <c>surface-plan</c>（材质）+ <c>surface-decor</c>（阶段集）+ <c>surface-light</c>（高光）；</para>
/// <para>失败 ⇒ false + 原因码（禁静默空位图）。</para>
/// </summary>
public sealed class CpuSurfaceBackend : ISurfaceRenderBackend
{
    /// <summary>最近一次单卡合成的绘制报告（诊断/像素断言：引擎关闭时 specular 仍应落笔）。</summary>
    public static SurfacePaintReport LastReport { get; private set; } = SurfacePaintReport.Empty;

    /// <summary>裁片缓存条目上限（每条约一张卡面尺寸位图；按版本/源裁剪，超限整体清空）。</summary>
    private const int CropCacheCapacity = 64;

    /// <summary>
    /// 按帧复用的卡背景裁片：键含「源图身份 + 背景帧版本 + 取样矩形（含模糊外扩）+ 裁片尺寸/DPI」。
    /// <para>作用：同帧同卡重绘（指针/光照变化）不再每帧 new 一张卡面位图
    /// （裁片引用稳定 ⇒ 同帧同卡不再重复分配裁片位图）。</para>
    /// </summary>
    private readonly Dictionary<BackdropCropKey, Bitmap> _crops = new();
    private readonly object _cropSync = new();

    /// <summary>裁片缓存的键（全值类型 ⇒ 默认相等语义即正确）。</summary>
    private readonly record struct BackdropCropKey(
        int SourceId, long Version, Rectangle Requested, Rectangle Clipped, Size CropSize, int Dpi);

    /// <summary>后端类别。</summary>
    public SurfaceBackendKind Kind => SurfaceBackendKind.Cpu;

    /// <summary>CPU 后端始终就绪。</summary>
    public PortStatus Status => PortStatus.Ready(PortKind.Frame);

    /// <inheritdoc />
    public Bitmap? RenderPageField(
        SurfaceDecorBundle decor,
        SurfaceViewport viewport,
        SurfaceLightState? light,
        SurfaceRenderFacts facts,
        SurfaceFrameBudget budget)
    {
        if (!viewport.IsValid) return null;

        var bitmap = new Bitmap(viewport.Width, viewport.Height);
        try
        {
            if (viewport.Dpi > 0) bitmap.SetResolution(viewport.Dpi, viewport.Dpi);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);
            // 页面场归 CPU 内部实现（引擎路径由 EngineSurfaceBackend 覆盖）。
            SurfaceAmbientScene.PaintHostSurface(
                viewport, "pagefield:" + viewport.Width + "x" + viewport.Height, graphics,
                enginePort: null, log: null, new SurfaceFrameLightContext(light, facts, 0));
            return bitmap;
        }
        catch (Exception)
        {
            bitmap.Dispose();
            return null;
        }
    }

    /// <inheritdoc />
    public bool TryRender(SurfaceBackendRequest request, out Bitmap? face, out string reason)
    {
        face = null;
        reason = string.Empty;

        var card = request.Card;
        var cardViewport = SurfaceViewportPixels.Card(request.Viewport, card.BoundsDip);

        // 槽级解析（唯一契约）：plan 承载 ⇒ 用 plan；plan 缺槽但档里声明了该槽 ⇒ 用声明的族材质；
        // 两者都没有 ⇒ 显式缺失。**本后端不再用 `?? Global` 静默换皮**：缺失时由调用方按显式失败记账。
        var binding = SurfaceSlotMaterials.Resolve(request.Plan, request.Decor.MaterialSlot);
        var material = binding.Material;
        if (material is null)
        {
            // 显式多态失败：原因码取受控码（catalog-not-ready / slot-material-absent），不外推为「用全局材质兜住」。
            reason = SurfaceReasonCode.MaterialMissing(binding.Code, binding.Slot);
            binding.Announce(card.Key);
            return false;
        }

        // 面几何唯一真源：面 = 卡 + 2·pad，内容偏移到 (pad,pad)（与引擎同一份定义，不再各算一套）。
        var geometry = SurfaceFaceGeometry.ForCard(card.BoundsDip, request.Viewport, material);
        var bitmap = new Bitmap(geometry.FacePx.Width, geometry.FacePx.Height);
        Bitmap? backdropCrop = null;
        try
        {
            if (cardViewport.Dpi > 0) bitmap.SetResolution(cardViewport.Dpi, cardViewport.Dpi);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            var bounds = geometry.ContentPx;
            var backdrop = BackdropForCard(
                request.Backdrop, geometry, cardViewport,
                SurfaceFaceGeometry.ComputeBlurMarginPx(
                    material, request.Viewport.Scale, request.Facts?.Glass.Spec.BlurSigma), out backdropCrop);
            var lightContext = new SurfaceFrameLightContext(request.Light, request.Facts, 0);
            var plan = request.Decor.Plan;

            // 无引擎（engine-not-started）时玻璃由本后端兑现：逐项真值读兑现表的 cpu 行，
            // 本后端不再自行判「哪项兑现不了」（那是同一事实的第二份判定）。
            var glassSpec = request.Facts?.Glass.Spec;
            var delivery = glassSpec?.DeliveryOf(SurfaceGlassCompute.Cpu);
            var glass = glassSpec?.ForDelivery(SurfaceGlassCompute.Cpu);

            // Base + Dynamic（含 specular 高光）。
            LastReport = SurfacePaintEngine.Paint(
                graphics, bounds, material, backdrop, request.Light, SurfacePaintScope.All,
                glass: glass);

            if (delivery is { Missing.Count: > 0 })
            {
                // 机器可读完整名（如 T2/optics=blur）：同完整名 ⇔ 同光学项集合，可直接 grep/对拍。
                LastReport = LastReport.Merge(new SurfacePaintReport(
                    0, 0, 0, 0, 0,
                    SurfaceDegradationSet.From(new[]
                    {
                        SurfaceDegradation.Create(
                            SurfaceReason.CarrierVisualDivergence, SurfaceDegradationStage.Cpu,
                            SurfaceDegradationScope.Face, card.Key, delivery.Name),
                    })));
            }

            // 「解析到了但不合规」必须在同一份绘制报告里可见（先画完再合并，避免被 Paint 的返回值覆盖）。
            if (binding.Gap is not null)
            {
                RecordSlotGap(binding, card.Key);
            }

            if (plan.Paints(SurfacePaintStage.Chrome))
            {
                // chrome 位图按「卡尺度、原点 0」构建，再整体平移进面的内容矩形。
                var saved = graphics.Save();
                try
                {
                    graphics.TranslateTransform(bounds.X, bounds.Y);
                    SurfaceAmbientScene.PaintPanelChrome(
                        card.Key, cardViewport, graphics,
                        new Rectangle(0, 0, geometry.CardPx.Width, geometry.CardPx.Height),
                        material, lightContext);
                }
                finally
                {
                    graphics.Restore(saved);
                }
            }

            if (plan.Paints(SurfacePaintStage.FrameEdge))
            {
                if (!SurfaceFrameEdgePainter.TryDraw(
                        graphics, bounds, SurfaceEdgeMode.FrameHost, material, cardViewport.Dpi, out var edgeReason)
                    && !string.IsNullOrEmpty(edgeReason))
                {
                    reason = SurfaceReasonCode.FrameEdge(edgeReason);
                }

                // 「槽存在但材质无边源」是结构事实：按材质审计入账，不信绘制侧的原因串。
                var edgeGap = SurfaceSlotMaterials.AuditEdge(material);
                if (edgeGap is not null)
                {
                    RecordSlotGap(binding with { Gap = edgeGap }, card.Key);
                }
            }

            face = bitmap;
            return true;
        }
        catch (Exception exception)
        {
            bitmap.Dispose();
            reason = SurfaceReasonCode.CpuRenderFailed(exception.GetType().Name);
            return false;
        }
        finally
        {
            backdropCrop?.Dispose();
        }
    }

    /// <summary>
    /// 槽级缺口入账（**唯一实现**）：既有降级账本（<see cref="Share.SurfacePaint.Compat.SkinDiagnostics.Gaps"/>）
    /// + 本次绘制报告各记一次。
    /// <para>账本供门禁读「按理由」的计数（与 <c>SurfaceGapKind</c> 同一通道、同一受控码）；报告供宿主日志看到
    /// 「这张卡为什么不够好」。两者都不改材质选择，只让缺口可数、可定位。</para>
    /// </summary>
    private static void RecordSlotGap(in SurfaceSlotBinding binding, string subject)
    {
        binding.Announce(subject);
        if (binding.Gap is not { } gap || !SurfaceMaterialGap.IsGap(gap)) return;

        LastReport = LastReport.Merge(new SurfacePaintReport(
            0, 0, 0, 0, 0,
            SurfaceDegradationSet.From(new[]
            {
                SurfaceDegradation.Create(
                    SurfaceReason.PlanMaterialDegraded, SurfaceDegradationStage.Cpu,
                    SurfaceDegradationScope.Face, subject,
                    SurfaceMaterialGap.Code(gap) + ":" + (binding.Slot.Length == 0 ? "-" : binding.Slot)),
            })));
    }

    /// <summary>
    /// 按卡的屏幕原点从背景帧**取卡矩形 ⊕ 模糊外扩**（与引擎 Origin/UV 同一口径），
    /// 外扩那圈是卷积余量，避免核在卡边被 clamp（02 §3.6）。
    /// <para>取不到（无背景 / 载荷不是位图 / 与图像不相交）⇒ null：绘制侧按声明降级，不伪造。</para>
    /// </summary>
    private Image? BackdropForCard(
        SurfaceTextureFrame? frame, SurfaceFaceGeometry geometry, SurfaceViewport cardViewport, int blurMarginPx,
        out Bitmap? owned)
    {
        owned = null;
        if (frame is not { Available: true }
            || frame.Content is not Image image
            || image.Width <= 0
            || image.Height <= 0)
        {
            return null;
        }

        var cardRequested = SurfaceFaceGeometry.BackdropRequestPixels(geometry, image.Size, frame);
        var scaleX = (double)geometry.CardPx.Width / Math.Max(1, cardRequested.Width);
        var scaleY = (double)geometry.CardPx.Height / Math.Max(1, cardRequested.Height);
        // 外扩在卡像素口径给出：先换帧像素取样，再按整数卡像素分配裁片（内区原点与卡原点同格）。
        var marginX = (int)Math.Ceiling(blurMarginPx / scaleX);
        var marginY = (int)Math.Ceiling(blurMarginPx / scaleY);
        var requested = Rectangle.Inflate(cardRequested, marginX, marginY);
        var clipped = Rectangle.Intersect(requested, new Rectangle(Point.Empty, image.Size));
        if (clipped.Width <= 0 || clipped.Height <= 0) return null;

        var cropMargin = new Size(
            SurfaceRasterSpace.Base96.PixelRound((float)(marginX * scaleX)),
            SurfaceRasterSpace.Base96.PixelRound((float)(marginY * scaleY)));
        var cropSize = new Size(
            geometry.CardPx.Width + cropMargin.Width * 2, geometry.CardPx.Height + cropMargin.Height * 2);
        var key = new BackdropCropKey(
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(image), frame.Version,
            requested, clipped, cropSize, cardViewport.Dpi);

        lock (_cropSync)
        {
            if (_crops.TryGetValue(key, out var cached)) return cached;
        }

        // 帧与卡的 DIP→像素比可能不同：按比例把交集放回卡矩形，不隐式拉伸整帧。
        // 取整只走 SurfaceRasterSpace（03 §3.1）：同一交集在裁片坐标系里只落一次格点。
        var raster = SurfaceRasterSpace.Base96;
        var destination = raster.Rect(new RectangleF(
            (float)(cropMargin.Width + (clipped.X - requested.X) * scaleX),
            (float)(cropMargin.Height + (clipped.Y - requested.Y) * scaleY),
            (float)(clipped.Width * scaleX),
            (float)(clipped.Height * scaleY)));

        var crop = new Bitmap(cropSize.Width, cropSize.Height);
        if (cardViewport.Dpi > 0) crop.SetResolution(cardViewport.Dpi, cardViewport.Dpi);
        using (var graphics = Graphics.FromImage(crop))
        {
            graphics.Clear(Color.Transparent);
            graphics.DrawImage(image, destination, clipped, GraphicsUnit.Pixel);
        }

        lock (_cropSync)
        {
            PruneCropsLocked(key);
            if (_crops.TryGetValue(key, out var raced))
            {
                // 并发绘制同一张卡：后到者丢弃自己那份，统一用先到的那份（保证引用稳定 ⇒ 模糊缓存可命中）。
                crop.Dispose();
                return raced;
            }

            _crops[key] = crop;
        }

        // 缓存持有 ⇒ 调用方（finally backdropCrop?.Dispose()）不释放。
        owned = null;
        return crop;
    }

    /// <summary>
    /// 剔除不属于当前背景帧/当前源图的裁片，并在超容量时整体清空（只保留本次键）。
    /// <para>背景每换一帧才需要新裁片，所以「版本不同」即可判定为过期，无需 LRU 记账。</para>
    /// </summary>
    private void PruneCropsLocked(BackdropCropKey current)
    {
        if (_crops.Count == 0) return;

        if (_crops.Count >= CropCacheCapacity)
        {
            foreach (var pair in _crops)
            {
                if (!pair.Key.Equals(current)) pair.Value.Dispose();
            }

            _crops.Clear();
            return;
        }

        List<BackdropCropKey>? stale = null;
        foreach (var pair in _crops)
        {
            if (pair.Key.SourceId != current.SourceId || pair.Key.Version != current.Version)
                (stale ??= new List<BackdropCropKey>()).Add(pair.Key);
        }

        if (stale is null) return;
        foreach (var key in stale)
        {
            if (_crops.Remove(key, out var dead)) dead.Dispose();
        }
    }
}
