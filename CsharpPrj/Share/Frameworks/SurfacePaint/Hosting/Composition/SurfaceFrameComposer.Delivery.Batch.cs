#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Card.Contract.Plan;
using Card.Surface.Contract.SurfaceField;
using ContractFramework.Tokens;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using MathematicalAlgorithms.Lighting;
using MathematicalAlgorithms.Surface;
using Modules.Frameworks.FrameLink.Beat;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.Cpu;
using Share.SurfacePaint.Engine;
using Share.SurfaceVolume;
using Share.SurfaceVolume.Assembly;
using Share.SurfaceVolume.Eval;
using Share.SurfaceVolume.Model;
using Share.SurfaceVolume.Optical;
using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;
using Share.SurfacePaint.Geometry;
using Share.SurfacePaint.FramePlan;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Raster;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

public sealed partial class SurfaceFrameComposer
{
    // ---- 引擎批量通道（唯一路径）----
    // 仅「本帧无分层累加器」时生效：此时 20 卡共用同一背景、卡间无像素依赖，可合并成 1 次跨边界调用。
    // 分层生效（累加器非空）⇒ 卡 N 的裁片依赖卡 N−1 的面 ⇒ 必须逐卡；批量入口仍存在但每次只装 1 卡，
    // 只剩「命名段复用」收益，调用次数回落到 20（不是通用 20→1 优化）。
    private static long _batchFrames;
    private static long _batchBatchCards;

    /// <summary>本进程走批量通道的帧数（验收：分层关时应 ≈ 合成帧数）。</summary>
    public static long BatchFrames => Interlocked.Read(ref _batchFrames);

    /// <summary>本进程经批量通道提交的卡片数。</summary>
    public static long BatchBatchCards => Interlocked.Read(ref _batchBatchCards);

    /// <summary>
    /// 批量产面：一次跨边界调用 + 逐卡归因。
    /// <para>前置条件：调用方已确认本帧无分层累加器（卡间无像素依赖），因此不需要裁片、叠入与层日志。</para>
    /// <para>批量通道**自身**逐卡检查取消：跨边界调用不可拆分，但批内每卡的归因/建面都可取消。</para>
    /// <para>耗时与单卡分支同口径累加进本帧的 <c>cardsPrimaryMs</c> / <c>cardsRendered</c>（同一 <c>composeClock</c>）。</para>
    /// </summary>
    private void FlushBatch(
        List<PendingCard> pending, ISurfaceRenderBackend backend, SurfaceCardDelivery delivery,
        Dictionary<string, SurfaceCardFace> faces, SurfaceViewport viewport, CancellationToken ct,
        List<SurfacePixelInputs> pixelInputs, Stopwatch composeClock,
        ref double cardsPrimaryMs, ref int cardsRendered, ref int glassSlotDisabled,
        string windowId, List<SurfaceDegradation> degradations, ref string? partialReason)
    {
        var count = pending.Count;
        // 帧级单后端（B3）：批量通道不按「上一批未就绪」缩减提交面，整批一次提交；
        // 玻璃槽没有面 ⇒ 该槽就地禁用（不整拍作废），非玻璃槽仍按原通道产面。
        var submitCount = count;

        var requests = new SurfaceBackendRequest[submitCount];
        for (var i = 0; i < submitCount; i++) requests[i] = pending[i].Request;

        var bitmaps = new Bitmap?[submitCount];
        var reasons = new string[submitCount];
        var absences = new SurfaceFaceAbsenceStage[submitCount];
        var receipts = new SurfaceFaceReceipt[submitCount];
        var engineStarted = composeClock.Elapsed.TotalMilliseconds;
        try
        {
            backend.TryRenderMany(requests, bitmaps, reasons, absences, receipts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 批量入口本身失败 ⇒ 全批按未产出处理，逐卡继续走回退/记账，不杀整帧。
            for (var i = 0; i < submitCount; i++) reasons[i] = ex.GetType().Name;
        }
        finally
        {
            // 引擎侧耗时：整批一次跨边界调用的墙钟（含批内逐卡读回），口径与单卡分支的 TryRender 段一致。
            cardsPrimaryMs += composeClock.Elapsed.TotalMilliseconds - engineStarted;
            // 与单卡分支同口径：cardsRendered = 真正请求过主后端的卡数（探针批只有 1）。
            cardsRendered += submitCount;
        }

        MergeEngineDegradations(delivery.Degradations);

        for (var i = 0; i < count; i++)
        {
            Interlocked.Increment(ref _batchCancelChecks);
            ct.ThrowIfCancellationRequested();

            var item = pending[i];
            // 本卡规格来自自己的槽（请求事实里已带）+ 本拍运行期覆盖（同槽禁用后沿用回退形态）。
            var declared = item.Request.Facts?.Glass.Spec;
            var glass = declared is null
                ? null
                : SlotSpecOf(item.Entry.MaterialSlot, declared, delivery.Overrides);
            try
            {
                var face = bitmaps[i];
                var reason = reasons[i] ?? string.Empty;
                // 与单卡共用同一交付语义（结算/槽禁用/回退/建面/缓存），只是主后端结果来自批量调用。
                var outcome = delivery.Commit(new SurfaceCardDeliveryJob(
                    item.Card, item.Entry, item.CardLight, item.Material, item.Request, glass,
                    face, face is not null, reason, item.PointerTouched, Layered: false,
                    CardLayered: false,
                    DisableSlotOnFailure: glass?.EmitsBackdrop ?? false,
                    AbsenceHint: absences[i],
                    SlotAlreadyDisabled: delivery.Overrides.ContainsKey(item.Entry.MaterialSlot),
                    Receipt: receipts[i]));
                if (outcome.SlotDisabled) glassSlotDisabled++;
                faces[item.Card.Key] = outcome.CardFace;
                pixelInputs.Add(outcome.Inputs);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 单卡失败 ⇒ 该卡缺面 + Partial（与单卡通道同语义）：整帧继续交付，其余卡像素不受影响。
                // 失败事实与原因文本走唯一载体/唯一拼装点（SurfaceFrameCardFailure / NoteCardFailure）。
                NoteCardFailure(
                    ref partialReason, windowId, SurfaceFrameCardFailure.StageBatch,
                    item.Card.Key, item.Entry.MaterialSlot, ex);
                degradations.Add(SurfaceDegradation.Create(
                    SurfaceReason.CardFaceMissing, SurfaceDegradationStage.Compose,
                    SurfaceDegradationScope.Card, subject: item.Card.Key));
            }
        }

        Interlocked.Increment(ref _batchFrames);
        Interlocked.Add(ref _batchBatchCards, submitCount);
    }

    /// <summary>
    /// 把引擎侧 <c>degradations[]</c>（已由 <see cref="EngineSurfaceBridge"/> 解析为结构化集）并入本帧清单。
    /// <para>只搬运结构化条目，不再经过字符串；失败路径没有帧对象可挂，故由 bridge 的线程暂存产出、每次调用后立即取走。</para>
    /// </summary>
    private static void MergeEngineDegradations(List<SurfaceDegradation> target)
    {
        var engine = EngineSurfaceBridge.TakeDegradations();
        if (engine.Count == 0) return;
        foreach (var item in engine) target.Add(item);
    }

    /// <summary>
    /// 本卡是否已有**卡级**降级（主体 == 本卡 key）。
    /// <para>主体是卡 key 的降级都只可能由本卡的结算产生（CPU 回退 / 短路 / 无面 / 声明缺失 / 叠入失败），
    /// 因此「折叠跳过」不能把这批卡算成干净：<c>folded</c> 与 <c>CardFaceFallback</c> 此前会对同一张卡
    /// 给出两个互斥结论（W4）。</para>
    /// </summary>
    private static bool HasCardDegradation(List<SurfaceDegradation> degradations, string cardKey)
    {
        for (var i = 0; i < degradations.Count; i++)
        {
            if (string.Equals(degradations[i].Subject, cardKey, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    /// <summary>
    /// 经端口取本卡下层只读快照（含代次 / 裁剪 / 几何）；失败 ⇒ 记账并返回 null。
    /// <para>调用方据此**逐槽禁用玻璃**，而不是自行 Crop 或退回窗口级背景。</para>
    /// </summary>
    private static SurfaceLowerLayerSnapshot? SnapshotLayered(
        ISurfaceLowerLayerSource? source,
        SurfaceCardGeometry card,
        ResolvedMaterial? material,
        SurfaceViewport viewport,
        Rectangle? clipDip,
        List<SurfaceDegradation> degradations,
        out SurfaceDegradation? degraded)
    {
        degraded = null;
        if (source is null) return null;

        var scale = viewport.Scale;
        var pad = SurfaceFaceGeometry.ComputePadPx(material, scale);
        var blur = (int)Math.Ceiling(SurfaceLayerComposite.BlurMarginDip * scale);
        try
        {
            var snapshot = source.SnapshotFor(card, pad, blur, clipDip, out var reason);
            if (snapshot is null)
            {
                degraded = SurfaceDegradation.Create(
                    SurfaceReason.LayeredBackdropDegraded, SurfaceDegradationStage.Layer,
                    SurfaceDegradationScope.Layer, subject: card.Key, detail: reason);
                degradations.Add(degraded.Value);
            }

            return snapshot;
        }
        catch (Exception ex)
        {
            degraded = SurfaceDegradation.Create(
                SurfaceReason.LayeredBackdropException, SurfaceDegradationStage.Layer,
                SurfaceDegradationScope.Layer, subject: card.Key, detail: ex.GetType().Name);
            degradations.Add(degraded.Value);
            return null;
        }
    }

    /// <summary>
    /// 裁片失败是否只是「整卡在窗口外」（<c>crop-empty</c>）：这是卡级缺口，不是槽级供给失败。
    /// <para>槽级覆盖只应表达「该槽的背板供给能力不可用」，不能由单卡的可见性触发（E4）。</para>
    /// </summary>
    /// <param name="degraded">裁片降级记录。</param>
    private static bool IsCropEmpty(SurfaceDegradation degraded)
        => string.Equals(degraded.Detail, "crop-empty", StringComparison.Ordinal);

    /// <summary>经端口把已渲染卡面交回合成侧叠入；失败只影响该层（记账，不抛出）。</summary>
    private static bool CommitLayered(
        ISurfaceLowerLayerSource source, SurfaceCardFace face, List<SurfaceDegradation> degradations)
    {
        try
        {
            if (source.Commit(face, out var reason)) return true;
            degradations.Add(SurfaceDegradation.Create(
                SurfaceReason.LayeredBackdropHole, SurfaceDegradationStage.Layer,
                SurfaceDegradationScope.Layer, subject: face.Key, detail: reason));
        }
        catch (Exception ex)
        {
            degradations.Add(SurfaceDegradation.Create(
                SurfaceReason.LayeredBackdropException, SurfaceDegradationStage.Layer,
                SurfaceDegradationScope.Layer, subject: face.Key, detail: ex.GetType().Name));
        }

        return false;
    }

    /// <summary>逐槽规格：本拍运行期覆盖（槽禁用后的回退形态）优先，其次声明计划。</summary>
    private static SurfaceGlassSpec SlotSpecFor(
        SurfaceFrameCompositionPlan plan, string slot, Dictionary<string, SurfaceGlassSpec> overrides)
        => overrides.TryGetValue(slot, out var spec) ? spec : plan.SpecFor(slot);

    /// <summary>逐槽规格（批量通道：请求事实里已带声明规格）。</summary>
    private static SurfaceGlassSpec SlotSpecOf(
        string slot, SurfaceGlassSpec declared, Dictionary<string, SurfaceGlassSpec> overrides)
        => overrides.TryGetValue(slot, out var spec) ? spec : declared;

    /// <summary>
    /// 卡级光态（**唯一按卡采样点**）：窗口级光态已按窗口覆盖区塌缩成一个采样点，
    /// 这里用卡片矩形回采同一帧光场，让矩阵单元随卡片位置生效；指针成员从窗口级集合继承。
    /// </summary>
    private static SurfaceLightState? ResolveCardLight(
        SurfaceLightState? windowLight, SurfaceViewport viewport, SurfaceCardGeometry card)
    {
        if (windowLight is not { } state) return null;

        var originX = viewport.HostOriginXDip + card.BoundsDip.X;
        var originY = viewport.HostOriginYDip + card.BoundsDip.Y;
        var width = card.BoundsDip.Width;
        var height = card.BoundsDip.Height;

        // 只在「同一帧」回采样：签名不一致（光场已换帧）⇒ 退回窗口级重投影，避免跨帧混光。
        if (state.HasValue
            && SurfaceLightRegistry.Current is { } frame
            && (state.LightSignature == frame.Signature || state.LightSignature == frame.StableSignature))
        {
            var probe = new SurfaceLightProbe(
                (float)originX, (float)originY, width, height, ZOrder: 0, Dpi: viewport.HostDpi);
            var sample = SurfaceLightPort.Sample(frame, probe);
            if (sample.HasValue)
            {
                var resampled = SurfaceLightState.From(sample);
                // 成员集合以窗口级为准：环境光之外还有指针光，卡级只投影局部坐标，不重建成员。
                if (state.Emitters is { Count: > 0 }) resampled = resampled with { Emitters = state.Emitters };
                if (state.PointerWeight > 0f)
                {
                    resampled = resampled with
                    {
                        Specular = Math.Clamp(
                            sample.Specular * (1f + SurfaceLightPointer.SpecBoost * state.PointerWeight), 0f, 1f),
                    };
                }

                return resampled.ForCard(originX, originY, width, height);
            }
        }

        return state.ForCard(originX, originY, width, height);
    }
}
