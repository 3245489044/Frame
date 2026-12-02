#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using Modules.Frameworks.FrameLink.Pump;
using Modules.Frameworks.SurfaceFrame;
using Modules.Hardware.Graphics;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.FramePlan;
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
    private readonly ISurfacePresentationSource? _presentation;

    /// <summary>引擎载体能力（可采样背板、可自绘）：引擎侧采样由跨边界桥负责，能力不随 CPU 裁片事实变化。</summary>
    private static readonly SurfaceOpCapability EngineCapability =
        SurfaceOpCapability.Of(supportsBackdrop: true, supportsOwnerDraw: true);

    /// <summary>构造后端。</summary>
    /// <param name="port">引擎端口（只读就绪态）。</param>
    /// <param name="log">事件日志（可空）。</param>
    /// <param name="presentation">窗口级呈现设置源（null ⇒ 回落旧静态开关，迁移期行为不变）。</param>
    public EngineSurfaceBackend(
        ISurfaceEnginePort port, ISurfaceEventLog? log = null, ISurfacePresentationSource? presentation = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        // 容量唯一真源：设备深度经端口上报，泵/账本不再各自声明。
        SurfaceEngineFramePump.AttachPortCapacity(port);
        _log = log ?? NullSurfaceEventLog.Instance;
        _presentation = presentation;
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
                _port, _log, new SurfaceFrameLightContext(light, facts, 0),
                _presentation?.Current.NormalizedQuality,
                _presentation?.Current.EngineEnabled);
            return bitmap;
        }
        catch
        {
            // 异常不得吞成「正常空态」：释放后原样上抛，由组合器把异常类型记进帧级降级账
            // （null 只表示「端口未就绪 / 视口非法 ⇒ 本后端不产页场」，两种事实不得共用一个返回值）。
            bitmap.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public bool TryRender(SurfaceBackendRequest request, out Bitmap? face, out string reason)
        => TryRenderCore(request, out face, out reason, out _, out _);

    /// <inheritdoc />
    public bool TryRender(
        SurfaceBackendRequest request, out Bitmap? face, out string reason,
        out SurfaceFaceAbsenceStage absence)
        => TryRender(request, out face, out reason, out absence, out _);

    /// <summary>
    /// 产面并带回**像素来源回执**：帧自带 token 与本拍请求 token 的同期关系决定像素归属。
    /// <para>owner 认领（同一张卡上一拍的提交）返回的是**可用但滞后**的像素，回执据此标为 previous，
    /// 交付层必须拒绝把它登记为本拍请求的缓存产物。</para>
    /// </summary>
    public bool TryRender(
        SurfaceBackendRequest request, out Bitmap? face, out string reason,
        out SurfaceFaceAbsenceStage absence, out SurfaceFaceReceipt receipt)
    {
        var ok = TryRenderCore(request, out face, out reason, out var job, out var delivery);
        absence = ok
            ? SurfaceFaceAbsenceStage.Delivered
            : SurfaceFaceAbsence.Classify(reason, VerdictOf(job));
        receipt = ReceiptOf(job, delivery, ok);
        return ok;
    }

    /// <summary>单卡产面的唯一实现（两个入口只差「带不带归因投影」）。</summary>
    private bool TryRenderCore(
        SurfaceBackendRequest request, out Bitmap? face, out string reason,
        out SurfaceFrameJob? job, out FrameDeliveryReceipt delivery)
    {
        face = null;
        reason = string.Empty;
        job = null;
        delivery = FrameDeliveryReceipt.None;
        if (!CanRender(request, out reason, out var material) || material is null)
        {
            return false;
        }

        var card = request.Card;
        var cardViewport = SurfaceViewportPixels.Card(request.Viewport, card.BoundsDip);

        // 体积在 PrepareFrame 之后、发起端口调用之前挂载（WithVolumes 会随体积重算 token）。
        job = SurfaceEngineFramePump.PrepareFrame(
            cardViewport, material, request.Light,
            request.Budget.Quality.ToString().ToLowerInvariant(), request.WindowId,
            request.Backdrop, request.Facts?.Glass.Spec, _log, request.Budget, Role(request));
        job = job is null ? null : job with { Priority = PriorityOf(request) };
        job = WithPacingIdentity(job, request);
        job = SurfaceEngineVolumes.Attach(job, request, material);

        string jobReason = string.Empty;
        var frame = job is null
            ? null
            : SurfaceEngineFramePump.TryFrameJob(job, _port, _log, out jobReason, out delivery);
        if (frame is null)
        {
            // 逐卡原因必须随本次调用带回：进程级静态 LastReason 会被并发窗口/别的卡覆盖。
            reason = string.IsNullOrEmpty(jobReason) ? "engine-frame-missing" : jobReason;
            return false;
        }

        face = frame;
        return true;
    }

    /// <summary>把帧泵的交付回执投影成面回执（来源类别是唯一判据）。</summary>
    private static SurfaceFaceReceipt ReceiptOf(
        SurfaceFrameJob? job, in FrameDeliveryReceipt delivery, bool produced)
    {
        if (!produced || job is null) return SurfaceFaceReceipt.None;
        if (string.IsNullOrEmpty(delivery.FrameToken)) return SurfaceFaceReceipt.Unreported(job.Token);
        var source = delivery.ClaimsByToken
            ? SurfaceFacePixelSource.Current
            : SurfaceFacePixelSource.Previous;
        return new SurfaceFaceReceipt(job.Token, delivery.FrameToken, delivery.FrameSubject, source);
    }

    /// <summary>读帧泵账本里该作业的最近结论（只读；作业缺失 ⇒ null）。</summary>
    private static FrameSubjectVerdict? VerdictOf(SurfaceFrameJob? job)
        => job is not null
           && SurfaceEngineFramePump.TryCardVerdict(job.Domain, job.Token, out var verdict)
            ? verdict
            : null;

    /// <summary>
    /// 限流角色 = 材质槽（<see cref="SurfaceBackendRequest.Decor"/> 的槽名）。
    /// <para>面板壳与卡片可能落到同一材质 id（如 <c>panel_surface</c> → <c>panel_card_ref</c>），
    /// 只按内容键限流/冷却会让壳的失败把卡的额度一起吃掉；槽名由声明给出，不在宿主另造分类。</para>
    /// </summary>
    private static string Role(SurfaceBackendRequest request) => request.Decor.MaterialSlot;

    /// <summary>
    /// 节奏身份 + 生产者身份：把卡键并入作业的内容 token，并把「窗口|卡键」写进请求的 subject。
    /// <para>为什么：节奏键是「域|角色|内容」，角色=材质槽、内容若只写材质 id，同槽的多张卡会共用同一个冷却键——
    /// 一张大卡一拍未就绪就把同槽其余卡一起冷却（<c>region_surface</c> 的十张卡即如此）。
    /// 卡键让冷却/连续计数逐卡归属；只改节奏身份，不动帧 token 与像素缓存。</para>
    /// <para>subject 同理但不进 token：它让设备侧把回读泳道收敛到「每卡一条」，
    /// 并让配对按 owner 认领（见 <c>FrameDeliveryLedger.Claims</c>）。窗口前缀保证跨窗口不撞键。</para>
    /// </summary>
    private static SurfaceFrameJob? WithPacingIdentity(SurfaceFrameJob? job, SurfaceBackendRequest request)
    {
        if (job is null) return null;
        var subject = string.IsNullOrEmpty(request.WindowId)
            ? request.Card.Key
            : request.WindowId + "|" + request.Card.Key;
        return job with
        {
            ContentToken = job.ContentToken + "|" + request.Card.Key,
            Request = job.Request with { Subject = subject },
        };
    }

    /// <summary>提交优先级：声明需要背板像素的玻璃槽先拿本拍额度（其余 0）。</summary>
    private static int PriorityOf(SurfaceBackendRequest request)
        => request.Facts?.Glass.Spec is { EmitsBackdrop: true } ? 1 : 0;

    /// <summary>
    /// 单卡/批量共用的准入判据（唯一实现；两入口不得各写一份）。
    /// <para>无环境光 ⇒ 本后端不出卡面（交 CPU 静态 sheen 兜底，避免冷启动黑卡）；这不是「引擎不可用」。</para>
    /// </summary>
    private bool CanRender(
        SurfaceBackendRequest request, out string reason, out ResolvedMaterial? material)
    {
        reason = string.Empty;
        material = null;
        if (!_port.Status.IsReady)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.PortNotReady);
            return false;
        }

        if (request.Light is not { HasValue: true })
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.LightUnavailable);
            return false;
        }

        var binding = SurfaceSlotMaterials.Resolve(request.Plan, request.Decor.MaterialSlot, request.Materials);
        material = binding.Material;
        if (material is null)
        {
            // 槽级缺口必须可数：与 CPU 后端同一契约、同一账本、同一受控码（缺失时不再静默改用全局材质）。
            reason = "material-missing:" + binding.Code + ":"
                     + (binding.Slot.Length == 0 ? "-" : binding.Slot);
            binding.Announce(request.Card.Key);
            return false;
        }

        // 「解析到了但不合规」（plan 缺槽兜底 / 面等于页色 / 无边源）同样入账：引擎侧没有绘制报告可挂，只进既有降级账本。
        binding.Announce(request.Card.Key);

        // F5：与 CPU 共用同一份计划裁决——无步骤面不发起跨边界调用（本面本就不产像素）。
        // 计划构建异常不得改变引擎行为：此处只读，异常由上层 catch 转成 engine 失败原因。
        // 计划来自帧会话（键含后端与背板事实）；无会话则本地构建。
        // 背板事实由执行侧发布到会话（同卡同后端只发布一次），影子只读该事实，不再自算第二份。
        var engineSession = request.Plans;
        var engineFact = SurfaceBackdropFactResolver.Resolve(
            SurfaceBackendKind.Engine, request.Backdrop, cpuPixelSourceResolved: false);
        if (engineSession is not null)
        {
            engineFact = engineSession.PublishFact(request.Card.Key, SurfaceBackendKind.Engine, engineFact);
        }

        var planned = (engineSession is { } enginePlans
                ? enginePlans.Plan(request, SurfaceBackendKind.Engine, engineFact.Sampled, EngineCapability)
                : SurfaceFramePlanner.Build(
                    SurfaceFramePlanRequestFactory.FromCard(
                        request, EngineCapability,
                        SurfaceFramePlanRequestFactory.BackdropFact(request, engineFact.Sampled))))
            .Faces;
        if (planned.Count > 0 && planned[0].Steps.Count == 0)
        {
            reason = "plan-no-steps:" + planned[0].Reason;
            return false;
        }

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
        => TryRenderManyCore(requests, faces, reasons, null, null);

    /// <inheritdoc />
    public void TryRenderMany(
        IReadOnlyList<SurfaceBackendRequest> requests, Bitmap?[] faces, string[] reasons,
        SurfaceFaceAbsenceStage[] absences)
        => TryRenderManyCore(requests, faces, reasons, absences, null);

    /// <inheritdoc />
    public void TryRenderMany(
        IReadOnlyList<SurfaceBackendRequest> requests, Bitmap?[] faces, string[] reasons,
        SurfaceFaceAbsenceStage[] absences, SurfaceFaceReceipt[] receipts)
        => TryRenderManyCore(requests, faces, reasons, absences, receipts);

    /// <summary>批量产面的唯一实现（<paramref name="absences"/>/<paramref name="receipts"/> = null ⇒ 不投影）。</summary>
    private void TryRenderManyCore(
        IReadOnlyList<SurfaceBackendRequest> requests, Bitmap?[] faces, string[] reasons,
        SurfaceFaceAbsenceStage[]? absences, SurfaceFaceReceipt[]? receipts)
    {
        var jobs = new SurfaceFrameJob?[requests.Count];
        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            if (!CanRender(request, out var reason, out var material) || material is null)
            {
                reasons[i] = reason;
                if (absences is not null) absences[i] = SurfaceFaceAbsence.Classify(reason);
                continue;
            }

            jobs[i] = SurfaceEngineFramePump.PrepareFrame(
                SurfaceViewportPixels.Card(request.Viewport, request.Card.BoundsDip), material, request.Light,
                request.Budget.Quality.ToString().ToLowerInvariant(), request.WindowId,
                request.Backdrop, request.Facts?.Glass.Spec, _log, request.Budget, Role(request));
            if (jobs[i] is { } prepared)
            {
                jobs[i] = prepared with { Priority = PriorityOf(request) };
            }

            jobs[i] = WithPacingIdentity(jobs[i], request);
            jobs[i] = SurfaceEngineVolumes.Attach(jobs[i], request, material);
            if (jobs[i] is null)
            {
                reasons[i] = "engine-frame-missing";
                if (absences is not null) absences[i] = SurfaceFaceAbsenceStage.FaceBuildFailed;
            }
        }

        var bitmaps = SurfaceEngineFramePump.TryFrameManyDetailed(
            jobs, _port, _log, out var batchReasons, out var deliveries);
        for (var i = 0; i < requests.Count; i++)
        {
            faces[i] = bitmaps[i];
            if (receipts is not null) receipts[i] = ReceiptOf(jobs[i], deliveries[i], bitmaps[i] is not null);
            if (bitmaps[i] is not null)
            {
                if (absences is not null) absences[i] = SurfaceFaceAbsenceStage.Delivered;
                continue;
            }

            reasons[i] = string.IsNullOrEmpty(batchReasons[i])
                ? (string.IsNullOrEmpty(reasons[i]) ? "engine-frame-missing" : reasons[i])
                : batchReasons[i];
            if (absences is not null)
            {
                absences[i] = SurfaceFaceAbsence.Classify(reasons[i], VerdictOf(jobs[i]));
            }
        }
    }
}
