#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using Card.Contract.Plan;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using Share.SurfacePaint.Engine;
using Share.SurfacePaint.FramePlan;
using Share.SurfacePaint.Geometry;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>一次逐卡交付的输入（单卡与批量共用同一形态）。</summary>
internal readonly record struct SurfaceCardDeliveryJob(
    SurfaceCardGeometry Card,
    SurfaceDecorEntry Entry,
    SurfaceLightState? CardLight,
    ResolvedMaterial? Material,
    SurfaceBackendRequest Request,
    SurfaceGlassSpec? Spec,
    Bitmap? Face,
    bool Rendered,
    string Reason,
    bool PointerTouched,
    bool Layered,
    bool CardLayered,
    bool DisableSlotOnFailure,
    SurfaceFaceAbsenceStage AbsenceHint = SurfaceFaceAbsenceStage.Delivered,
    bool SlotAlreadyDisabled = false,
    SurfaceFaceReceipt Receipt = default);

/// <summary>一次逐卡交付的结果（面 + 最终规格 + 最终后端 + 实际背板 + 像素来源回执）。</summary>
internal readonly record struct SurfaceCardDeliveryResult(
    SurfaceCardFace CardFace,
    SurfacePixelInputs Inputs,
    SurfaceGlassSpec? Spec,
    SurfaceBackendKind Kind,
    SurfaceTextureFrame? UsedBackdrop,
    bool Rendered,
    bool Reused,
    bool SlotDisabled,
    string Reason,
    SurfaceFaceReceipt Receipt);

/// <summary>
/// 逐卡交付（**唯一实现**）：主后端结果 → 结算（复用/缺面记账）→ 槽禁用 → 同后端回退重产 → 建面 → 缓存。
/// <para>旧实现把这段逻辑在「卡循环」与 <c>FlushBatch</c> 各写一遍；两处对 <c>faceKey=null</c>、
/// <c>faceReused</c>、<c>Owned</c> 的处理必须同步修改，否则缓存/所有权口径漂移。收敛到本类后，
/// 单卡与批量只差「主后端怎么调」，交付语义只有一份。</para>
/// <para>帧内不切后端：回退重产只允许同一后端，失败即留缺口（保持 <c>CpuFallbackFaces==0</c> /
/// <c>BackendSwitches==0</c> 不变式）。</para>
/// </summary>
internal sealed class SurfaceCardDelivery
{
    private static long _engineReadbackNotReadyBeats;

    private readonly ISurfaceRenderBackend _backend;
    private readonly SurfaceCardFaceCache _cardFaces;
    private readonly SurfaceFrameAssembly _assembly;
    private readonly List<SurfaceDegradation> _degradations;
    private readonly Dictionary<string, SurfaceGlassSpec> _overrides;
    private readonly SurfaceCompositionCapability _composition;
    private readonly SurfaceViewport _viewport;

    /// <summary>引擎返回「readback 未就绪」瞬态的尝试次数（进程级累计）。</summary>
    public static long EngineReadbackNotReadyBeats
        => System.Threading.Interlocked.Read(ref _engineReadbackNotReadyBeats);

    public SurfaceCardDelivery(
        ISurfaceRenderBackend backend,
        SurfaceCardFaceCache cardFaces,
        SurfaceFrameAssembly assembly,
        List<SurfaceDegradation> degradations,
        Dictionary<string, SurfaceGlassSpec> overrides,
        SurfaceCompositionCapability composition,
        SurfaceViewport viewport)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _cardFaces = cardFaces ?? throw new ArgumentNullException(nameof(cardFaces));
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        _degradations = degradations ?? throw new ArgumentNullException(nameof(degradations));
        _overrides = overrides ?? throw new ArgumentNullException(nameof(overrides));
        _composition = composition;
        _viewport = viewport;
    }

    /// <summary>本帧降级账（批量引擎段并入用；与合成器共用同一实例）。</summary>
    internal List<SurfaceDegradation> Degradations => _degradations;

    /// <summary>本帧运行期槽覆盖（批量分支读当前规格用；与合成器共用同一实例）。</summary>
    internal Dictionary<string, SurfaceGlassSpec> Overrides => _overrides;

    /// <summary>交付一张卡（唯一实现）；失败不抛出，按缺面/回退如实返回。</summary>
    public SurfaceCardDeliveryResult Commit(in SurfaceCardDeliveryJob job)
    {
        var glass = job.Spec;
        var face = job.Face;
        var rendered = job.Rendered;
        var reason = job.Reason;
        var primaryReason = reason;
        var kind = _backend.Kind;
        var receipt = job.Receipt;
        // 像素归属的唯一判据：回执说「这张面属于本拍请求」才允许以本拍请求键入缓存。
        // 异步回读落后时后端会按 owner 认领上一拍的帧，把它登记为本拍键的产物会让该面永久命中旧像素（E4）。
        var pixelCurrent = receipt.Source == SurfaceFacePixelSource.None || receipt.IsCurrent;
        // R1：分层帧不给键（面含前序卡裁片，跨帧复用会粘旧像素）。
        var faceKey = job.Layered
            ? (SurfaceCardFaceCache.Key?)null
            : CardFaceKeyOf(
                job.Card.Key, job.Card, job.Material, job.CardLight, job.PointerTouched,
                _viewport, _composition, job.Request.Backdrop,
                SurfacePixelInputs.GlassTokenOf(glass));

        // 归因骨架单源：瞬态计数、同键好帧复用、光学缺项、空面记账都在 SettleCardFace 里。
        var settled = SettleCardFace(
            job.Request, face, rendered, reason, kind,
            _degradations, glass, job.Card.Key,
            _composition, reuseKey: faceKey);
        face = settled.Face;
        rendered = settled.Rendered;
        kind = settled.Kind;
        var usedBackdrop = settled.UsedBackdrop;
        var reused = settled.Reused;

        // 帧内后端一致性（B3 判据载体）：后端被换掉 ⇒ 记账；主后端未给面 ⇒ 降级计数。
        if (kind != _assembly.Backend) _assembly.NoteBackendSwitch();
        if (!rendered) _assembly.NoteFallback();

        var slotDisabled = false;
        // 「本拍没提交」（槽节流/冷却/配额）与「已提交未回读」（预热/积压）都是节奏结论，不是该槽能力失败：
        // 若据此禁用整槽，玻璃会在第一次拿不到额度时就整帧降为实心，永远等不到下一拍。
        var schedulingSkip = job.AbsenceHint == SurfaceFaceAbsenceStage.NotSubmitted
                             || SurfaceFaceAbsence.IsNotSubmitted(reason);
        var transient = SurfaceFrameReasonLine.IsTransient(reason);
        if (job.DisableSlotOnFailure && glass is { EmitsBackdrop: true } && !rendered
            && !schedulingSkip && !transient)
        {
            // 该槽就地禁用玻璃：规格降为回退形态并用它重产这一张卡。
            // 只有该卡重产也失败时才留空面（记账，不否决整帧）。
            glass = DisableSlot(
                job.Entry.MaterialSlot, glass, job.Material, job.Card.Key,
                string.IsNullOrEmpty(reason) ? "engine-no-face" : reason,
                _overrides, _degradations);
            slotDisabled = true;
            faceKey = null;
            reused = false;
            rendered = TryRenderFallbackFace(
                job.Request, glass, _backend, out face, out reason, out receipt);
            pixelCurrent = receipt.Source == SurfaceFacePixelSource.None || receipt.IsCurrent;
            usedBackdrop = null;
        }

        SurfaceMaterialFrameDocument? frameDocument = null;
        job.Request.Plans?.TryLatestDocument(job.Card.Key, SurfaceBackendKind.Cpu, out frameDocument);
        // 所有权相位前置（UI-7）：先把引擎好帧交给缓存（内部持锁克隆），再合成/提交该面。
        // 原顺序是「先合成再克隆」——克隆发生时帧泵可能正在使用同一 GDI+ 位图，
        // 实测抛 "Object is currently in use elsewhere"（surface.refresh.failed.card @ Store）。
        // 入缓存的前提是「像素属于本拍请求」：滞后像素已由帧泵按自己的 token 落缓存，这里不得再登记一次。
        if (!reused && kind == SurfaceBackendKind.Engine && face is not null && faceKey is { } storeKey
            && pixelCurrent)
            _cardFaces.Store(storeKey, face);


        var cardFace = BuildCardFace(
            job.Card, job.Entry, job.CardLight, job.Material, face, kind,
            _viewport, job.PointerTouched, usedBackdrop, job.CardLayered && usedBackdrop is not null,
            glass, out var inputs) with
        {
            PixelCurrent = pixelCurrent,
            PixelSource = receipt.Token,
            FrameDocument = kind == SurfaceBackendKind.Cpu ? frameDocument : null,
        };
        // 复用的克隆归帧库释放（Owned=true）；首次的引擎好帧入缓存（内部再克隆一份）。
        // 入缓存的前提是「像素属于本拍请求」：滞后像素已由帧泵按自己的 token 落缓存，这里不得再登记一次。
        if (reused) cardFace = cardFace with { Owned = true };

        // 缺面归因的唯一写点：上游环节（未提交 / 已提交未读 / 回读被拒 / 建面失败）是主事实；
        // 槽禁用是正交事实，单独携带，绝不再覆盖上游环节（否则 slot-paced 与 frame-not-ready 无法区分）。
        if (cardFace.Face is null && !cardFace.Inherited)
        {
            var slotWasDisabled = job.SlotAlreadyDisabled || slotDisabled;
            // 上游环节优先；只有「槽已禁用且没有任何可归因原因」时才落到 SlotDisabled 这个显式类别，
            // 保证五类之和恒等于缺面卡数，差 0 可复算（不靠 quietly 跳过）。
            var upstream = job.AbsenceHint != SurfaceFaceAbsenceStage.Delivered
                ? job.AbsenceHint
                : string.IsNullOrEmpty(primaryReason) && slotWasDisabled
                    ? SurfaceFaceAbsenceStage.SlotDisabled
                    : SurfaceFaceAbsence.Classify(primaryReason);
            cardFace = cardFace with
            {
                Absence = upstream,
                AbsenceSlotDisabled = slotWasDisabled,
                AbsenceReason = primaryReason,
                AbsenceSlot = job.Entry.MaterialSlot,
            };

            // 缺面降级只在**最终面无面**时记一次：主渲染失败但回退重产成功的卡不该留在缺面账里，
            // 否则降级种类计数会恒多出 1（实测 CardFaceMissing=20 vs ΣAbsence=19）。
            var finalTransient = SurfaceFrameReasonLine.IsTransient(reason);
            _degradations.Add(SurfaceDegradation.Create(
                SurfaceReason.CardFaceMissing, SurfaceDegradationStage.Compose,
                SurfaceDegradationScope.Card, subject: job.Card.Key,
                detail: finalTransient
                    ? null
                    : $"slot={job.Entry.MaterialSlot} backend={kind} reason={reason}"));
        }

        return new SurfaceCardDeliveryResult(
            cardFace, inputs, glass, kind, usedBackdrop, rendered, reused, slotDisabled, reason, receipt);
    }

    /// <summary>
    /// 逐槽禁用玻璃：本拍该槽降为 <see cref="SurfaceGlassSpec.WithoutBackdrop"/> 形态并记一条卡级降级，
    /// 同槽后续卡直接沿用。**效果级局部失败**：不回溯已产出的面、不触发整帧重跑。
    /// </summary>
    public static SurfaceGlassSpec DisableSlot(
        string slot, SurfaceGlassSpec current, ResolvedMaterial? material, string cardKey, string cause,
        Dictionary<string, SurfaceGlassSpec> overrides, List<SurfaceDegradation> degradations)
    {
        var fallbackKey = SurfaceSlotSpecResolver.FallbackKeyOf(material, slot);
        var fallback = current.WithoutBackdrop(fallbackKey, "glass-slot-disabled:" + cause);
        overrides[slot] = fallback;
        degradations.Add(SurfaceDegradation.Create(
            SurfaceReason.GlassUnsupported, SurfaceDegradationStage.Compose,
            SurfaceDegradationScope.Card, subject: cardKey,
            detail: "glass-slot-disabled:slot=" + slot + ":" + cause));
        return fallback;
    }

    /// <summary>产单卡面（单卡与批量共用同一构造，避免指纹/所有权口径漂移）。</summary>
    /// <param name="backdrop">本卡**实际**采样的 backdrop（分层裁片或窗口背景；不是期望值/上一次的值）。</param>
    /// <param name="cardLayered">本卡是否实际使用了分层裁片（**逐卡事实**；不是帧级「本帧有累加器」）。</param>
    /// <param name="inputs">本卡的像素输入（整帧指纹的逐卡来源，与面指纹同一实例）。</param>
    public static SurfaceCardFace BuildCardFace(
        SurfaceCardGeometry card, SurfaceDecorEntry entry, SurfaceLightState? cardLight,
        ResolvedMaterial? material, Bitmap? face, SurfaceBackendKind renderedKind,
        SurfaceViewport viewport, bool pointerTouched, SurfaceTextureFrame? backdrop, bool cardLayered,
        SurfaceGlassSpec? glass, out SurfacePixelInputs inputs)
    {
        var faceBoundsDip = FaceBoundsDipOf(card, material, viewport);
        inputs = FaceFingerprint(
            card, entry, cardLight, material, pointerTouched, faceBoundsDip, backdrop, cardLayered,
            glass, renderedKind.ToString());
        return new(
            card.Key,
            card.BoundsDip,
            material?.MaterialId ?? entry.MaterialSlot,
            material is null ? entry.MaterialSlot : SurfacePaintSession.FingerprintOf(material),
            entry.Role,
            entry.Depth,
            face,
            Owned: face is not null && renderedKind == SurfaceBackendKind.Cpu,
            Inherited: false,
            Fingerprint: inputs.Token())
        {
            FaceBoundsDip = faceBoundsDip,
            // 玻璃身份的唯一写入点：槽规格身份 ∩ 材质像素身份（取更弱一侧）。
            // 材质像素为 PrecompositeOpaque / 回退 flat 时，GlassIdentity = FlatOnly，本卡的 Glass 必为 false；
            // 因此「Glass=true 而像素是 flat_fill」在构造期即不可能成立。
            // 需求轴（EmitsBackdrop）只决定要不要取背板像素，不能用来判断「还是不是玻璃」。
            Identity = CardGlassIdentityOf(glass, material),
        };
    }

    /// <summary>
    /// 卡面玻璃身份（**唯一收敛点**）：槽规格身份 ∩ 材质像素身份，取更弱一侧。
    /// <para>材质像素为 <c>null</c>（测试/未解析）时只信规格；材质像素给出
    /// <see cref="SurfaceGlassIdentity.FlatOnly"/> 时无条件把卡压成 FlatOnly——这是
    /// 「预合成不透明 / flat 回退」不得声称玻璃的类型层保证。</para>
    /// </summary>
    /// <param name="glass">该槽规格（可为 null）。</param>
    /// <param name="material">该槽已解析材质（可为 null）。</param>
    private static SurfaceGlassIdentity CardGlassIdentityOf(SurfaceGlassSpec? glass, ResolvedMaterial? material)
    {
        var surface = glass?.Identity ?? SurfaceGlassIdentity.FlatOnly;
        return material?.GlassIdentity is { } pixels
            ? SurfaceGlassIdentityRules.Weaker(surface, pixels)
            : surface;
    }

    /// <summary>
    /// 单卡像素输入（**指纹唯一派生点**）：面指纹与整帧指纹的逐卡段都取 <see cref="SurfacePixelInputs.Card"/>。
    /// <para>返回像素输入实例而不是哈希串：同一实例既用于 <see cref="SurfaceCardFace.Fingerprint"/>（取 <c>Token()</c>），
    /// 也进整帧指纹，避免两处各自拼字段。字段列表单源在 <see cref="SurfacePixelInputs"/>。</para>
    /// </summary>
    /// <param name="cardLayered">本卡是否实际使用了分层裁片（逐卡事实；与帧级 <c>Layered</c> 不同）。</param>
    public static SurfacePixelInputs FaceFingerprint(
        SurfaceCardGeometry card, SurfaceDecorEntry entry, SurfaceLightState? light, ResolvedMaterial? material,
        bool pointerTouched, RectangleF faceBoundsDip, SurfaceTextureFrame? backdrop, bool cardLayered,
        SurfaceGlassSpec? glass = null, string renderedKind = "unknown")
        => SurfacePixelInputs.Card(
            card, entry, faceBoundsDip, light, material, pointerTouched, backdrop, cardLayered, glass, renderedKind);

    /// <summary>面矩形（DIP）：卡矩形外扩材质 pad（与 <see cref="SurfaceFaceGeometry.ComputePadPx"/> 同一正算）。</summary>
    public static RectangleF FaceBoundsDipOf(
        SurfaceCardGeometry card, ResolvedMaterial? material, SurfaceViewport viewport)
    {
        var scale = viewport.Scale;
        if (scale <= 0f) return card.BoundsDip;
        var padDip = SurfaceFaceGeometry.ComputePadPx(material, scale) / scale;
        if (padDip <= 0f) return card.BoundsDip;

        var bounds = card.BoundsDip;
        return new RectangleF(
            bounds.X - padDip, bounds.Y - padDip, bounds.Width + padDip * 2, bounds.Height + padDip * 2);
    }

    /// <summary>
    /// 卡面缓存键（R1 四元组）：卡键 + 期望面尺寸 + 光签名 + 合成模式令牌。
    /// <para>光签名必须与面指纹同一枚令牌：指针命中的卡用动态令牌（<c>CacheToken</c>），
    /// 否则动态光下的卡会被静态令牌误命中，粘上一张旧光斑的面。</para>
    /// <para>任一项取不到 ⇒ null（本拍不复用），禁补齐默认值。</para>
    /// </summary>
    private static SurfaceCardFaceCache.Key? CardFaceKeyOf(
        string cardKey, SurfaceCardGeometry card, ResolvedMaterial? material, SurfaceLightState? cardLight,
        bool pointerTouched, SurfaceViewport viewport, SurfaceCompositionCapability composition,
        SurfaceTextureFrame? backdrop, string glassToken)
    {
        var lightToken = pointerTouched ? cardLight?.CacheToken : cardLight?.StaticCacheToken;
        if (string.IsNullOrWhiteSpace(lightToken)) return null;
        var geometry = SurfaceFaceGeometry.ForCard(card.BoundsDip, viewport, material);
        // 合成模式 + 背景代次 + 玻璃令牌 + 材质指纹：
        // 玻璃↔实心换源、或材质更换而 pad/光/玻璃参数不变时，旧面必须失效，否则粘旧像素。
        // 材质指纹与 SurfacePixelInputs.Card 的 MaterialToken 同源（SurfacePaintSession.FingerprintOf）。
        var materialToken = material is null ? "no-material" : SurfacePaintSession.FingerprintOf(material);
        var compositionToken = composition.Mode.ToString()
                               + "/bd" + (backdrop?.Version ?? -1L).ToString(CultureInfo.InvariantCulture)
                               + "/glass=" + glassToken
                               + "/mat=" + materialToken;
        // 背板按卡屏幕原点裁片：位移必须换面，否则复用到「旧位置背景 + 旧阴影」的面（P-C1/P-C2）。
        var scale = viewport.Scale > 0f ? viewport.Scale : 1f;
        return SurfaceCardFaceCache.KeyOf(
            cardKey,
            geometry.FacePx.Width,
            geometry.FacePx.Height,
            (int)Math.Round(geometry.OriginXDip * scale),
            (int)Math.Round(geometry.OriginYDip * scale),
            lightToken,
            compositionToken);
    }

    /// <summary>一次「主后端结果 → 同键复用 → 归因记账」的结算。</summary>
    /// <param name="Face">最终可用的卡面（失败 ⇒ null）。</param>
    /// <param name="Rendered">最终是否有像素。</param>
    /// <param name="Kind">最终出像素的后端。</param>
    /// <param name="UsedBackdrop">最终实际参与绘制的背景（回退可能换成窗口级）。</param>
    private readonly record struct CardSettlement(
        Bitmap? Face, bool Rendered, SurfaceBackendKind Kind, SurfaceTextureFrame? UsedBackdrop, bool Reused);

    /// <summary>
    /// 单卡与批量共用的**唯一归因骨架**：瞬态计数 → 同键好帧复用 → 光学缺项 → 空面记账。
    /// <para>兜底（逐卡改打 CPU）已删除：失败只如实返回，由槽级禁用处置（否则就是半玻璃半实心）。</para>
    /// </summary>
    private CardSettlement SettleCardFace(
        SurfaceBackendRequest request, Bitmap? face, bool rendered, string reason,
        SurfaceBackendKind kind,
        List<SurfaceDegradation> degradations, SurfaceGlassSpec? glassSpec, string cardKey,
        SurfaceCompositionCapability composition, SurfaceCardFaceCache.Key? reuseKey)
    {
        // 「请求过引擎」是瞬态尝试计数的前提：CPU 后端根本没问引擎，它的原因码不是引擎返回值。
        // 按段解析（不是整串等值）：桥的复合码是 `分类码|明细`，warming 在明细段里。
        var transient = kind != SurfaceBackendKind.Cpu && (!rendered || face is null)
                        && SurfaceFrameReasonLine.IsTransient(reason);
        if (transient) System.Threading.Interlocked.Increment(ref _engineReadbackNotReadyBeats);

        var usedBackdrop = request.Backdrop;
        // 引擎没给面时只允许复用同键好帧（幂等重试），不再改打 CPU 替身。
        // 取消不是失败：保持上一帧（由调用方按取消处理），不进入本段。
        if ((!rendered || face is null)
            && kind != SurfaceBackendKind.Cpu
            && !SurfaceFrameReasonLine.IsCanceled(reason))
        {
            // R1：同键好帧复用（同卡键 / 同尺寸 / 同光签名 / 同合成令牌 ⇒ 像素等价）。
            if (reuseKey is { } key && _cardFaces.TryRent(key, out var cachedFace) && cachedFace is not null)
            {
                SurfaceFramePlanShadow.Record(request, composition, true, kind, "card-face-reuse");
                return new CardSettlement(cachedFace, true, kind, usedBackdrop, true);
            }
        }

        // CPU 算路的光学缺项入既有帧级账（唯一可见出口；不新增账本）。
        RecordCpuOptics(degradations, rendered, kind, glassSpec, cardKey);

        if (!rendered || face is null)
        {
            // 缺面降级不在本方法记账：槽禁用可能在本方法之后用回退规格重产成功，
            // 那一刻记账会造成「降级账有条目、最终面有像素」的结构性差 1（见 Commit 的最终面判据）。
            return new CardSettlement(null, false, kind, usedBackdrop, false);
        }

        // F0/F2 影子：逐卡冻结现状结论 + 真实帧计划（成功/失败同记；关闭开关时零行为变化）。
        SurfaceFramePlanShadow.Record(request, composition, rendered, kind, reason);

        return new CardSettlement(face, rendered, kind, usedBackdrop, false);
    }

    /// <summary>
    /// CPU 算路缺项入**既有**帧级降级账：只在本卡真的由 CPU 出像素、且该算路缺项时记一条。
    /// <para>这是 <see cref="SurfaceGlassDeliveryView.Missing"/> 的唯一上层出口——不再写进无人读的 CPU 静态报告。</para>
    /// </summary>
    private static void RecordCpuOptics(
        List<SurfaceDegradation> degradations, bool rendered, SurfaceBackendKind kind,
        SurfaceGlassSpec? spec, string cardKey)
    {
        if (!rendered || kind != SurfaceBackendKind.Cpu) return;
        if (spec?.DeliveryOf(SurfaceGlassCompute.Cpu) is not { Missing.Count: > 0 } view) return;
        degradations.Add(SurfaceDegradation.Create(
            SurfaceReason.CarrierVisualDivergence, SurfaceDegradationStage.Cpu,
            SurfaceDegradationScope.Face, subject: cardKey, detail: view.Name));
    }

    /// <summary>
    /// 用回退规格为单卡重产像素（**只允许同一后端**）：仍产不出面 ⇒ 该卡留缺口。
    /// <para>为什么不再改打 CPU：逐卡换后端会让「整帧单后端 / <c>CpuFallbackFaces==0</c> / B3
    /// <c>BackendSwitches==0</c>」三条既有判据同时失真（E1）。单后端不变式优先，失败诚实留空。</para>
    /// </summary>
    private static bool TryRenderFallbackFace(
        SurfaceBackendRequest request, SurfaceGlassSpec fallback,
        ISurfaceRenderBackend frameBackend,
        out Bitmap? face, out string reason, out SurfaceFaceReceipt receipt)
    {
        var fallbackRequest = request with
        {
            Facts = request.Facts is { } facts
                ? facts with { Glass = facts.Glass with { Spec = fallback } }
                : null,
            // 回退形态不采背板：请求里不留裁片引用，避免后端按旧规格取样。
            Backdrop = null,
        };

        return frameBackend.TryRender(fallbackRequest, out face, out reason, out _, out receipt)
               && face is not null;
    }
}
