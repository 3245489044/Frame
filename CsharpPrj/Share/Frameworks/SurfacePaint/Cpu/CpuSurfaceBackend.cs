#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using Modules.Frameworks.SurfaceFrame;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.FramePlan;
using Share.SurfacePaint.FramePlan.Rasterizers.Gdi;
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
        catch
        {
            // 异常不得吞成「正常空态」：释放后原样上抛，由组合器把异常类型记进帧级降级账
            // （null 只表示「本后端按前置条件不产页场」，两种事实不得共用一个返回值）。
            bitmap.Dispose();
            throw;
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
            // 模糊落笔只取裁片中心内区（与 legacy BackdropInnerSource 同一口径）；裁片外圈只作卷积余量。
            RectangleF? backdropSource = null;
            if (backdrop is not null)
            {
                var inner = SurfaceFaceGeometry.BackdropInnerSource(backdrop.Size, geometry.CardPx);
                backdropSource = new RectangleF(inner.X, inner.Y, inner.Width, inner.Height);
            }
            else if (request.Backdrop is { Available: true, Content: Image windowImage }
                     && windowImage.Width > 0 && windowImage.Height > 0)
            {
                // 裁片失败（越界/无交集）但窗口级来源可用：直接以窗口图为源，按源矩形取样。
                var requested = SurfaceFaceGeometry.BackdropRequestPixels(geometry, windowImage.Size, request.Backdrop);
                var clipped = Rectangle.Intersect(requested, new Rectangle(Point.Empty, windowImage.Size));
                if (clipped.Width > 0 && clipped.Height > 0)
                {
                    backdrop = windowImage;
                    backdropSource = new RectangleF(clipped.X, clipped.Y, clipped.Width, clipped.Height);
                }
            }

            var lightContext = new SurfaceFrameLightContext(request.Light, request.Facts, 0);
            var plan = request.Decor.Plan;

            // F3-2：材质绘制由帧计划执行器兑现（「画什么」的唯一计算点 = L2 计划）。
            // 能力 = 载体能兑现的算子（CPU 可画 Blur/Tint…）；**来源有无**由背板事实单独给出，
            // 计划阶段据此把 Blur→Tint（不再让执行器「计划说有、运行时丢弃」）。
            // 计划来自帧会话（同卡同后端同背板事实只构建一次）；无会话（外部直调）才本地构建。
            // 背板事实帧内单点：执行后端在解析像素源之后发布，计划与会话共用同一份（同键只发布一次）。
            var session = request.Plans;
            var fact = SurfaceBackdropFactResolver.Resolve(
                SurfaceBackendKind.Cpu, request.Backdrop, cpuPixelSourceResolved: backdrop is not null);
            if (session is not null)
            {
                fact = session.PublishFact(card.Key, SurfaceBackendKind.Cpu, fact);
            }

            var framePlan = session is { } plans
                ? plans.Plan(request, SurfaceBackendKind.Cpu, fact.Sampled, SurfaceOpCapability.Full)
                : SurfaceFramePlanner.Build(
                    SurfaceFramePlanRequestFactory.FromCard(
                        request, SurfaceOpCapability.Full,
                        SurfaceFramePlanRequestFactory.BackdropFact(request, fact.Sampled)));
            if (framePlan.Faces.Count > 0)
            {
                var raster = new GdiFrameRasterizer().Rasterize(
                    new GdiFrameTarget(graphics, bounds, backdrop, request.Viewport.Scale)
                    {
                        SourceRect = backdropSource,
                    },
                    framePlan.Faces[0]);
                // 一步都没落笔却有丢弃 ⇒ 显式失败（禁把「执行器兑现不了」当成功）；有落笔时的丢弃由计划问题面承接。
                if (raster.PaintedSteps == 0 && raster.DroppedSteps > 0)
                {
                    reason = SurfaceReasonCode.CpuRenderFailed(
                        "plan-op-unmapped:" + (raster.Issues.Count > 0 ? raster.Issues[0] : "unknown"));
                    bitmap.Dispose();
                    return false;
                }
            }

            // 「解析到了但不合规」必须可见（先画完再入账，避免入账顺序影响绘制）。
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
                // 双描边去重（P3/INV-3）：计划里已声明并兑现描边步 ⇒ 执行器不再补画同一条边。
                // 补边只剩「材质无描边来源」这一种结构事实，不再是第二条绘制路径。
                var plannedStroke = framePlan.Faces.Count > 0
                    && framePlan.Faces[0].Steps.Any(step => step.Op == SurfaceDrawOp.Stroke);
                if (!plannedStroke
                    && !SurfaceFrameEdgePainter.TryDraw(
                        graphics, bounds, SurfaceEdgeMode.FrameHost, material, cardViewport.Dpi, out var edgeReason)
                    && !string.Equals(
                        edgeReason, SurfaceFrameEdgePainter.MissingStrokeSourceReason, StringComparison.Ordinal))
                {
                    // 描边来源缺失是材质缺口：下面 AuditEdge 会把它记进缺口账本，面本身仍可用（不丢整张脸）。
                    // 其余原因（声明模式与渲染阶段自相矛盾 / 边界为空）是失败：成功返回值上没有任何 reason 读点，
                    // 若继续 return true 这条失败就整条丢失 ⇒ 显式返回 false + 原因。
                    reason = SurfaceReasonCode.FrameEdge(edgeReason ?? "unknown");
                    bitmap.Dispose();
                    return false;
                }

                // 「槽存在但材质无边源」是结构事实：按材质审计入账，不信绘制侧的原因串。
                // 审计与是否补画解耦：计划已画描边时同样要判「材质缺口」。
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
    /// 槽级缺口入账（**唯一实现**）：只进既有降级账本（<see cref="Share.SurfacePaint.Compat.SkinDiagnostics.Gaps"/>）。
    /// <para>账本供门禁读「按理由」的计数（与 <c>SurfaceGapKind</c> 同一通道、同一受控码），让「这张卡为什么不够好」
    /// 可数、可定位；不改材质选择。</para>
    /// </summary>
    private static void RecordSlotGap(in SurfaceSlotBinding binding, string subject)
    {
        binding.Announce(subject);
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
