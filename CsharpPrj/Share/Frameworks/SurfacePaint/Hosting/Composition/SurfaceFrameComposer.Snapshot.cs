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
    /// 验收落盘的逐卡语义事实（**唯一构造点**）：与 <see cref="DescribeGlassSlots"/> 读同一份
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

            var spec = SlotSpecFor(plan, entry.MaterialSlot, overrides);
            var delivered = faces.TryGetValue(card.Key, out var face) && face.Face is { Width: > 0, Height: > 0 };
            var optics = spec.EmitsBackdrop
                ? (spec.DeliveryOf(compute)?.Delivered is { } deliveredFeatures
                    ? SurfaceGlassDeliveryView.OpticsTextOf(deliveredFeatures)
                    : SurfaceGlassDeliveryView.OpticsUnknown)
                : SurfaceGlassDeliveryView.OpticsNone;
            // 卡级兑现在这里只有 1 张卡，但「要不要背板像素」仍是**该槽规格自己的裁决结果**
            // （与上一行 optics 的判据同一个属性），不按档位或抑制位反推。
            var fidelity = FidelityOf(spec.Tier, spec, backendKind, 1, delivered ? 0 : 1, spec.EmitsBackdrop);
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
    /// 本帧玻璃兑现等级（**单一词**，供日志/健康面/断言共用）：
    /// <c>exact</c> = 声明光学全兑现；<c>emulated</c> = 只能近似（含 CPU 回退/部分光学缺项）；
    /// <c>opaque</c> = 没有玻璃像素；<c>none</c> = 本帧没有可产面卡；<c>unknown</c> = 缺交付表。
    /// <para>判据顺序 = 「有没有面」→「窗口要不要背板像素」→「是不是玻璃」→「有没有交付表」→「兑现了多少」。
    /// 第二档必须由**窗口级裁决结果**（<paramref name="backdropPixelsWanted"/>）直接给出，不能从
    /// <see cref="SurfaceGlassSpec.BackdropSuppressed"/> 反推：后者只代表「材质主动关」，而
    /// <c>EmitsBackdrop</c> 是四条件合取（是玻璃 ∧ 未主动关 ∧ 准入放行 ∧ 本档仍有背板型光学），
    /// 其余三项任一为假同样零玻璃像素。同时<see cref="SurfaceGlassDegradationLedger.WithoutBackdrop"/>
    /// 会清空交付视图（「本规格已不采背板，保留会让读者读到相反结论」），若照常落到
    /// <c>view == null</c> ⇒ <c>unknown</c>，就把「已判定没有玻璃像素」与「从未合成/无证据」压成同一个词，
    /// 唯一表示前者的 <c>opaque</c> 永不命中
    /// （实测 2026-12-11 14:26 run：三帧全为 unknown/none/unknown，无一张有玻璃像素却无一行 opaque）。</para>
    /// </summary>
    private static string FidelityOf(
        GlassTier tier, SurfaceGlassSpec? spec, SurfaceBackendKind backendKind,
        int renderableCards, int missingFaces, bool backdropPixelsWanted)
    {
        var pixelCards = Math.Max(0, renderableCards - missingFaces);
        if (pixelCards <= 0) return SurfaceGlassFidelityText.None;
        // 窗口级已判定「不采背板像素」= 结论（不是无证据）：本帧不可能有玻璃像素。
        if (!backdropPixelsWanted) return SurfaceGlassFidelityText.Opaque;
        if (tier == GlassTier.Unsupported || spec is null) return SurfaceGlassFidelityText.Opaque;

        var compute = backendKind == SurfaceBackendKind.Cpu ? SurfaceGlassCompute.Cpu : SurfaceGlassCompute.Engine;
        var view = spec.DeliveryOf(compute);
        if (view is null) return SurfaceGlassFidelityText.Unknown;
        if (view.Delivered.Count == 0) return SurfaceGlassFidelityText.Opaque;
        return view.Missing.Count == 0 ? SurfaceGlassFidelityText.Exact : SurfaceGlassFidelityText.Emulated;
    }

    /// <summary>该算路兑现的光学项（缺表/无算路 ⇒ null = 未判定）。</summary>
    private static IReadOnlyList<SurfaceGlassFeature>? DeliveredFeaturesOf(SurfaceGlassSpec? spec, string compute)
    {
        if (spec is null || string.Equals(compute, SurfaceGlassDeliveryView.ComputeNone, StringComparison.Ordinal))
            return null;

        var cpu = spec.DeliveryOf(SurfaceGlassCompute.Cpu);
        var engine = spec.DeliveryOf(SurfaceGlassCompute.Engine);
        return compute switch
        {
            SurfaceGlassDeliveryView.ComputeCpu => cpu?.Delivered,
            SurfaceGlassDeliveryView.ComputeEngine => engine?.Delivered,
            SurfaceGlassDeliveryView.ComputeMixed => IntersectDelivered(cpu?.Delivered, engine?.Delivered),
            _ => null,
        };
    }

    /// <summary>本卡在其算路上交付的档位项数（同档并列时「交付更差」的判据；缺表 ⇒ 0）。</summary>
    private static int DeliveredCountOf(SurfaceGlassSpec? spec, SurfaceBackendKind kind)
    {
        if (spec is null) return 0;
        var compute = kind == SurfaceBackendKind.Cpu ? SurfaceGlassCompute.Cpu : SurfaceGlassCompute.Engine;
        return spec.DeliveryOf(compute)?.Delivered.Count ?? 0;
    }

    private static IReadOnlyList<SurfaceGlassFeature>? IntersectDelivered(
        IReadOnlyList<SurfaceGlassFeature>? left, IReadOnlyList<SurfaceGlassFeature>? right)
    {
        if (left is null || right is null) return null;
        var list = new List<SurfaceGlassFeature>(left.Count);
        for (var i = 0; i < left.Count; i++)
        {
            if (ContainsFeature(right, left[i])) list.Add(left[i]);
        }

        return list;
    }

    private static bool ContainsFeature(IReadOnlyList<SurfaceGlassFeature> features, SurfaceGlassFeature feature)
    {
        for (var i = 0; i < features.Count; i++)
        {
            if (features[i] == feature) return true;
        }

        return false;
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
