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
    /// <summary>
    /// 验收落盘的逐卡语义事实（**唯一构造点**）：与 <see cref="SurfaceGlassOutcome"/> 读同一份
    /// 声明计划 × 运行期槽覆盖，但保留结构字段供 frame.json 直接消费。
    /// </summary>
    private static IReadOnlyList<SurfaceAcceptanceSlot> BuildAcceptanceSlots(
        SurfaceFrameCompositionPlan plan, IReadOnlyList<SurfaceCardGeometry> ordered,
        SurfaceGatherFrame gather, Dictionary<string, SurfaceGlassSpec> overrides,
        SurfaceBackendKind backendKind, IReadOnlyDictionary<string, SurfaceCardFace> faces,
        IReadOnlyDictionary<string, SurfaceAcceptedBackdrop> backdrops)
    {
        if (ordered.Count == 0) return Array.Empty<SurfaceAcceptanceSlot>();

        var compute = backendKind == SurfaceBackendKind.Cpu ? SurfaceGlassCompute.Cpu : SurfaceGlassCompute.Engine;
        var channel = backendKind == SurfaceBackendKind.Cpu
            ? SurfaceGlassDeliveryView.ComputeCpu
            : SurfaceGlassDeliveryView.ComputeEngine;
        var slots = new List<SurfaceAcceptanceSlot>(ordered.Count);
        foreach (var card in ordered)
        {
            var entry = gather.Decor.For(card.Key) ?? SurfaceDecorEntry.Missing(card.Key, card.MaterialSlot);
            // 继承卡不产面、不参与验收配对。
            if (entry.Inherits) continue;

            var spec = SurfaceGlassOutcome.SpecForSlot(plan, entry.MaterialSlot, overrides);
            var delivered = faces.TryGetValue(card.Key, out var face) && face.Face is { Width: > 0, Height: > 0 };
            var optics = spec.EmitsBackdrop
                ? (spec.DeliveryOf(compute)?.Delivered is { } deliveredFeatures
                    ? SurfaceGlassDeliveryView.OpticsTextOf(deliveredFeatures)
                    : SurfaceGlassDeliveryView.OpticsUnknown)
                : SurfaceGlassDeliveryView.OpticsNone;
            // 卡级兑现在这里只有 1 张卡，但「要不要背板像素」仍是**该槽规格自己的裁决结果**
            // （与上一行 optics 的判据同一个属性），不按档位或抑制位反推。
            var fidelity = SurfaceGlassOutcome.FidelityOf(
                spec.Tier, spec, backendKind, 1, delivered ? 0 : 1, spec.EmitsBackdrop);
            var absence = face is null ? SurfaceFaceAbsenceStage.Delivered : face.Absence;
            var backdrop = backdrops.TryGetValue(card.Key, out var accepted)
                ? accepted
                : new SurfaceAcceptedBackdrop(false, "none", -1L, 0, 0, 0f, 0f);
            // 身份唯一取卡面（槽规格 ∩ 材质像素）；无卡面时才回退规格身份（无像素事实可读）。
            // 这样验收的 Glass / Realized 与卡面像素、t0 取材点同源，不再出现「face=FlatOnly 而 slot=玻璃」。
            var identity = face?.Identity ?? spec.Identity;
            slots.Add(new SurfaceAcceptanceSlot(
                card.Key,
                entry.MaterialSlot,
                SurfaceGlassDeliveryView.TierToken(spec.Tier),
                channel,
                spec.EmitsBackdrop,
                optics,
                fidelity,
                delivered,
                SurfaceFaceAbsence.StageCode(absence),
                identity,
                backdrop.Available,
                SurfaceAcceptanceValues.Of(spec),
                spec.Reason,
                spec.BackdropContent.ToString(),
                backdrop.Source,
                backdrop.Generation,
                backdrop.WidthPx,
                backdrop.HeightPx,
                backdrop.OriginXPx,
                backdrop.OriginYPx));
        }

        return slots;
    }

    /// <summary>
    /// 背板身份（验收旁路投影）：把交给引擎的 <see cref="SurfaceTextureFrame"/> 压成可落盘的事实。
    /// <para>原点按引擎同一口径换算：<c>卡片左上角在背板纹理里的位置</c>（像素）——
    /// 与 <see cref="SurfaceGlassCompositionMath.ToBackdropPixels"/> 同一 DPI 归一，不做第二套换算。</para>
    /// </summary>
    private static SurfaceAcceptedBackdrop DescribeAcceptedBackdrop(
        SurfaceTextureFrame? backdrop, SurfaceCardGeometry card, SurfaceViewport viewport)
    {
        if (backdrop is not { Available: true } frame)
            return new SurfaceAcceptedBackdrop(false, "none", -1L, 0, 0, 0f, 0f);

        var source = frame.Content switch
        {
            SurfaceBackdropView => "view",
            System.Drawing.Bitmap => "bitmap",
            string => "shm",
            null => "none",
            _ => "other",
        };
        var widthPx = frame.Coverage.Width > 0f
            ? (int)Math.Max(1f, SurfaceGlassCompositionMath.ToBackdropPixels(frame.Coverage.Width, frame.Dpi))
            : 0;
        var heightPx = frame.Coverage.Height > 0f
            ? (int)Math.Max(1f, SurfaceGlassCompositionMath.ToBackdropPixels(frame.Coverage.Height, frame.Dpi))
            : 0;
        // 卡片屏幕原点（DIP）：与引擎泵 viewport.OriginXDip 同源。
        var cardX = viewport.HostOriginXDip + card.BoundsDip.X;
        var cardY = viewport.HostOriginYDip + card.BoundsDip.Y;
        var originX = SurfaceGlassCompositionMath.CardOriginInBackdropPixels(
            frame.OriginX, cardX, frame.Dpi);
        var originY = SurfaceGlassCompositionMath.CardOriginInBackdropPixels(
            frame.OriginY, cardY, frame.Dpi);
        return new SurfaceAcceptedBackdrop(
            true, source, frame.Version, widthPx, heightPx, originX, originY);
    }



    /// <summary>
    /// 整帧指纹：帧级事实 + 逐卡像素输入，**委托** <see cref="SurfacePixelInputs.Frame"/>（唯一字段列表）。
    /// <para><paramref name="layered"/> 取本帧**实际**是否建成分层累加器（<c>composite is not null</c>），
    /// <paramref name="pageField"/>/<paramref name="input"/> 的 backdrop 同样取本帧实际值。</para>
    /// </summary>
    private static string FrameFingerprint(
        SurfaceFrameInput input,
        SurfaceGatherFrame gather,
        Bitmap? pageField,
        IReadOnlyList<SurfacePixelInputs> cards,
        bool layered)
    {
        // 帧键的字段口径只取 cards（单源）；逐卡段由 SurfacePixelInputs.Frame 内部按 Key 排序拼接。
        // 相位令牌必须进帧指纹：否则 hover/down 变化不改光斑/卡面，渲染器会判"输入等价"丢帧。
        return SurfacePixelInputs.Frame(
            input.WindowId, input.Viewport, gather.Light, gather.Budget.Quality.ToString(),
            PointerStateToken(input), pageField, input.Backdrop, layered, cards).Token();
    }
}
