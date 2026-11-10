#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Materials;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 引擎渲染后端（包装既有帧泵）：就绪才可调用；未就绪 ⇒ <see cref="PortStatus"/> 非 Ready。
/// <para>页面场走环境层的引擎路径（<c>TryFrameRaw</c>）；卡片面走 <see cref="SurfaceEngineFramePump.TryFrame"/>。</para>
/// </summary>
public sealed class EngineSurfaceBackend : ISurfaceRenderBackend
{
    private readonly ISurfaceEnginePort _port;
    private readonly ISurfaceEventLog _log;

    /// <summary>构造后端。</summary>
    /// <param name="port">引擎端口（只读就绪态）。</param>
    /// <param name="log">事件日志（可空）。</param>
    public EngineSurfaceBackend(ISurfaceEnginePort port, ISurfaceEventLog? log = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _log = log ?? NullSurfaceEventLog.Instance;
    }

    /// <summary>后端类别。</summary>
    public SurfaceBackendKind Kind => SurfaceBackendKind.Engine;

    /// <summary>端口就绪态（直接取端口事实，不缓存猜测）。</summary>
    public PortStatus Status => _port.Status;

    /// <inheritdoc />
    public Bitmap? RenderPageField(
        SurfaceDecorBundle decor,
        SurfaceViewport viewport,
        SurfaceLightState? light,
        SurfaceRenderFacts facts,
        SurfaceFrameBudget budget)
    {
        if (!viewport.IsValid || !_port.Status.IsReady) return null;

        var bitmap = new Bitmap(viewport.Width, viewport.Height);
        try
        {
            if (viewport.Dpi > 0) bitmap.SetResolution(viewport.Dpi, viewport.Dpi);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.Transparent);
            SurfaceAmbientScene.PaintHostSurface(
                viewport, "pagefield:" + viewport.Width + "x" + viewport.Height, graphics,
                _port, _log, new SurfaceFrameLightContext(light, facts, 0));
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
        if (!_port.Status.IsReady)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.PortNotReady);
            return false;
        }

        // 无环境光 ≠ 不可渲染：引擎只画有光帧；无光/仅指针交给 CPU（静态 sheen 兜底，避免冷启动黑卡）。
        // 保留 ToLight 的零光帧语义给页场等非卡片路径，本判据只作用于卡片后端。
        if (request.Light is not { HasValue: true })
        {
            reason = "light-unavailable";
            return false;
        }

        var material = request.Plan.FindMaterial(request.Decor.MaterialSlot)
                       ?? SurfaceMaterialCatalog.Global;
        if (material is null)
        {
            reason = "material-missing";
            return false;
        }

        // 无光 ≠ 不可渲染：泵的 ToLight 会产出零光帧（引擎照常出基底像素）。
        var card = request.Card;
        var cardViewport = request.Viewport.Card(card.BoundsDip);

        var frame = SurfaceEngineFramePump.TryFrame(
            cardViewport, material, request.Light,
            request.Budget.Quality.ToString().ToLowerInvariant(), _port,
            request.Backdrop, request.Facts?.Glass.Spec, _log);
        if (frame is null)
        {
            reason = string.IsNullOrEmpty(SurfaceEngineFramePump.LastReason)
                ? "engine-frame-missing"
                : SurfaceEngineFramePump.LastReason;
            return false;
        }

        face = frame;
        return true;
    }

    /// <summary>
    /// 批量产面：逐卡构建作业后**一次**跨边界调用；失败按卡归因（单卡失败不拖垮同批）。
    /// <para>
    /// 调用方必须保证卡间无像素依赖（分层累加器生效时不可批量）。
    /// </para>
    /// </summary>
    public void TryRenderMany(
        IReadOnlyList<SurfaceBackendRequest> requests, Bitmap?[] faces, string[] reasons)
    {
        if (!_port.Status.IsReady)
        {
            for (var i = 0; i < requests.Count; i++)
            {
                faces[i] = null;
                reasons[i] = SurfaceReasonCode.Of(SurfaceReason.PortNotReady);
            }

            return;
        }

        var jobs = new SurfaceFrameJob?[requests.Count];
        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            if (request.Light is not { HasValue: true })
            {
                reasons[i] = "light-unavailable";
                continue;
            }

            var material = request.Plan.FindMaterial(request.Decor.MaterialSlot)
                           ?? SurfaceMaterialCatalog.Global;
            if (material is null)
            {
                reasons[i] = "material-missing";
                continue;
            }

            jobs[i] = SurfaceEngineFramePump.PrepareFrame(
                request.Viewport.Card(request.Card.BoundsDip), material, request.Light,
                request.Budget.Quality.ToString().ToLowerInvariant(), request.Backdrop,
                request.Facts?.Glass.Spec, _log);
            if (jobs[i] is null) reasons[i] = "engine-frame-missing";
        }

        var bitmaps = SurfaceEngineFramePump.TryFrameMany(jobs, _port, _log, out var batchReasons);
        for (var i = 0; i < requests.Count; i++)
        {
            faces[i] = bitmaps[i];
            if (bitmaps[i] is not null) continue;

            reasons[i] = string.IsNullOrEmpty(batchReasons[i])
                ? (string.IsNullOrEmpty(reasons[i]) ? "engine-frame-missing" : reasons[i])
                : batchReasons[i];
        }
    }
}
