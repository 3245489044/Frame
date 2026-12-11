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
    /// 一次合成尝试（账本/前置闸之外的**全部**工作）：本帧逐槽规格 + 产面 + 收尾。
    /// <para>本帧后端由前置闸一次性选定；失败只在**槽级**就地降级（该槽改用材质声明的回退形态），
    /// 不再整帧换后端重跑。</para>
    /// </summary>
    private SurfaceFrameComposeAttempt ComposeAttempt(
        SurfaceFrameInput input, SurfaceGatherFrame gather, CancellationToken ct)
    {
        // 本拍开账（账槽换新）：上一拍的泵报告因此在结构上不可能被当成本拍读出。
        // 跳过拍/纯 CPU 拍不结账 ⇒ 读侧拿到 null，`source=none` 才只表示「本拍真的没跑」。
        // 持有引用而不是经 Current 反查：车道被取代时 Current 已指向新的一拍，
        // 反查会把旧拍的放弃登记写到新拍账上（一次取消污染下一拍的相位账）。
        var beatAccount = FrameBeatAccounts.Begin();

        // 分段计时（只诊断，不改合成结构）：回答「composeMs 到底花在哪一段」。
        var composeClock = Stopwatch.StartNew();
        var pageFieldMs = 0d;
        var cardsPrimaryMs = 0d;
        // CPU 回退已删除 ⇒ 该段结构上恒 0；字段保留以维持 compose 行的既有 schema。
        var cardsCpuMs = 0d;
        var buildFaceMs = 0d;
        var fingerprintMs = 0d;
        // 残差切片（B0）：把「segmentsSumMs 之外无分段覆盖」的部分拆成 准备/卡循环其余/批量/收尾，
        // 逐帧可复算 residualMs = segmentsSumMs − 已列各段；只计时，不改任何分支与顺序。
        var prepMs = 0d;
        var cardLoopMs = 0d;
        var batchMs = 0d;
        var tailMs = 0d;
        var residualMs = 0d;
        var cardsRendered = 0;
        var cardsBatched = 0;
        var gc0AtStart = GC.CollectionCount(0);
        var gc2AtStart = GC.CollectionCount(2);
        var allocAtStart = GC.GetAllocatedBytesForCurrentThread();

        var facts = gather.Facts ?? SurfaceRenderFactsReader.Read(input.Backdrop, _facts);
        // 回填单一来源：本帧事实解析一次，gather 与后续逐卡玻璃规格/快照共用同一实例。
        // 不回填时兼容入口（Compose(input)）会把逐卡规格读成 Opaque（第二来源 = 空）。
        gather = gather.WithFacts(facts);
        // 本帧计划会话（同卡同后端同背板事实只构建一次；执行发布、诊断读取）。
        var plans = new SurfaceFramePlanSession();
        // 计划级降级只在这里落一次结构化记录：既进整帧清单，也留一份计划段给快照的两段视图。
        // 计划条数直接读 gather.Plan.Degradations.Count（日志字段 planDegradations 的唯一来源），
        // 不再为「计数」额外维护一份 List。
        var planIssues = gather.Plan.Degradations;
        var planRecords = new SurfaceDegradation[planIssues.Count];
        var degradations = new List<SurfaceDegradation>(
            input.Degradations.Count + planIssues.Count + facts.Degradations.Count);
        foreach (var legacy in input.Degradations)
        {
            var record = SurfaceDegradation.FromLegacy(
                legacy, SurfaceDegradationStage.Declare, SurfaceDegradationScope.Window);
            if (record is { } value) degradations.Add(value);
        }

        for (var i = 0; i < planIssues.Count; i++)
        {
            var record = SurfaceDegradation.FromParts(
                planIssues[i].Code, planIssues[i].Detail,
                SurfaceDegradationStage.Plan, SurfaceDegradationScope.Frame);
            planRecords[i] = record;
            degradations.Add(record);
        }

        foreach (var legacy in facts.Degradations)
        {
            var record = SurfaceDegradation.FromLegacy(
                legacy, SurfaceDegradationStage.Plan, SurfaceDegradationScope.Frame);
            if (record is { } value) degradations.Add(value);
        }

        // 层序用真值：SurfaceDecorEntry.Depth（父链深度），而非恒为 0 的 DepthHint；
        // 同深度按面积降序（大的在下）、再按 Key 求全序 —— 保证「裁片只含更早叠入的层」，不可能取到自身。
        var ordered = input.Cards
            .OrderBy(card => DepthOf(gather, card))
            .ThenByDescending(card => (long)card.BoundsDip.Width * card.BoundsDip.Height)
            .ThenBy(card => card.Key, StringComparer.Ordinal)
            .ToList();

        // 后端唯一决策点（语义：无光且不需要背板 ⇒ CPU；声明引擎但未就绪 ⇒ 显式失败）。
        var picked = SurfaceBackendSelector.Select(
            _backends, _presentation, gather.Composition, gather.Budget, gather.Light,
            glassNeedsBackdrop: gather.Facts?.Glass.Spec.EmitsBackdrop == true);
        // **整帧唯一解析**：本帧只解析一次逐槽声明计划；之后每张卡只读自己槽的规格。
        var plan = SurfaceFrameCompositionPlan.Build(gather, ordered, picked);
        var backend = plan.Backend;
        // 无光但确实要画玻璃 ⇒ 引擎沿用零光态（HasValue=true 才过引擎准入）；纯实心帧保持原 null 语义。
        var windowLight = gather.Light
                          ?? (backend.Kind == SurfaceBackendKind.Engine ? ZeroLight : null);
        // 帧级后端定稿（B3）：本帧后续所有卡只读该值；任何一卡换后端都必须记进 assembly。
        var assembly = SurfaceFrameAssembler.Begin(backend.Kind, input.WindowId);

        prepMs = composeClock.Elapsed.TotalMilliseconds;

        // 页场前取消检查：此前只有逐卡检查，页场阶段整段不可取消（大窗口页场是单次长任务）。
        Interlocked.Increment(ref _pageFieldCancelChecks);
        // 页场是可选装饰：门户未开启/后端不可用 ⇒ 不生产、不阻断卡片。
        Bitmap? pageField = null;
        try
        {
            ct.ThrowIfCancellationRequested();

            if (SurfaceAmbientScene.Enabled)
            {
                var pageStarted = composeClock.Elapsed.TotalMilliseconds;
                // 页场光态剥离指针成员：页场从不落指针光斑（窗口级 PointerRadiusDips 恒 0 ⇒ 着色器 PointerFalloff 恒 0），
                // 但引擎请求 token 含 P{PointerToken} ⇒ 不剥离则指针每动一次页场缓存必 miss（整窗重渲）。
                // 剥离后像素逐位不变、页场可跨指针移动复用（这是「前置闸不得因页场整体禁用」的前提）。
                // 异常必须落账：后端已不再把异常吞成 null，这里的 catch 是页场失败的**唯一出口**
                // （否则「页场画崩了」会以「页场没开/不可用」的同一句降级出现在日志里）。
                var pageReason = string.Empty;
                try
                {
                    pageField = backend.RenderPageField(
                        gather.Decor, input.Viewport, SurfacePointerComposeSample.WithoutPointer(gather.Light),
                        facts, gather.Budget);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    pageReason = "page-field-exception:" + ex.GetType().Name;
                }

                pageFieldMs = composeClock.Elapsed.TotalMilliseconds - pageStarted;
                if (pageField is null)
                {
                    degradations.Add(SurfaceDegradation.Create(
                        SurfaceReason.PageFieldUnavailable, SurfaceDegradationStage.Compose,
                        SurfaceDegradationScope.Window, detail: pageReason));
                }

                MergeEngineDegradations(degradations);
            }
        }
        catch (OperationCanceledException)
        {
            // 出口自己登记（取消不是「什么都没做」）：本拍合成被中止，开销 = 已付出的合成墙钟。
            AbandonBeat(beatAccount, "page-field", composeClock);
            throw;
        }

        var faces = new Dictionary<string, SurfaceCardFace>(StringComparer.Ordinal);
        // 验收旁路：逐卡背板身份（引擎实际收到的 UV 输入）。只写不读像素路径。
        var acceptedBackdrops = new Dictionary<string, SurfaceAcceptedBackdrop>(StringComparer.Ordinal);

        // 整帧指纹的逐卡输入：与面指纹用**同一个** SurfacePixelInputs 实例（唯一字段列表），
        // 不再从 faces 的字符串指纹二次拼装（两份列表正是本次漏项的成因）。
        var pixelInputs = new List<SurfacePixelInputs>(input.Cards.Count);

        // 逐卡内容裁剪（框架层单点）：父卡有面 ⇒ 子面让出 gutter+圆角，父边界不可能被子面覆盖。
        // 判据只用结构事实（角色 + 几何包含），不读控件树，也不依赖载体遍历顺序。
        var clipBounds = ComputeContentClips(ordered, gather, input.Viewport);

        // B 路线（分层捕获）：一次 Compose 一个累加器；无声明组/关开关/无背景/非引擎后端 ⇒ 不建（零成本）。
        var composite = CreateComposite(input, plan.LayeredSpec, backend.Kind, degradations);
        var layered = composite is not null;
        // 下层像素端口：效果只经此取快照/交回成品面，不再自行 Crop/Put。
        var lowerLayers = (ISurfaceLowerLayerSource?)composite;
        var lowerKeys = new List<string>(ordered.Count);
        var layerEmitted = 0;
        var layerFolded = 0;
        // 被折叠但**不干净**的卡数：有卡级降级（无面 / 声明缺失…），行未落盘。
        // 与 layerFolded 分开：`folded` 只能表示「折叠跳过」，不能替读者断言「这卡没问题」（W4）。
        var degradedFolded = 0;
        var layerVersion = 0L;
        // 批量通道的挂起卡（仅「无分层累加器」时非空）：这 20 卡共用同一背景、彼此无像素依赖，
        // 可合并成 1 次跨边界调用；分层生效时保持逐卡（卡 N 的裁片依赖卡 N−1 的面）。
        var pendingBatch = composite is null
                           && backend.Kind == SurfaceBackendKind.Engine
                           && ordered.Count > 1
            ? new List<PendingCard>(ordered.Count)
            : null;

        // 本帧计数：真正产面的卡数（非继承）。
        var renderableCards = 0;
        // 回退/短路口径均已删除（整帧原子后不存在「帧内改打 CPU」）；快照字段保留并恒 0（schema 不变）。
        var shortCircuitedCards = 0;
        // 本帧诊断：帧档 = 逐槽规格里最严的一档；原因 = 单一或 mixed:g=<背板槽>,f=<回退槽>。
        var frameGlassTier = plan.FrameSpec.Tier;
        var frameGlassReason = plan.Reason;
        var frameGlassRealizedSpec = (SurfaceGlassSpec?)plan.FrameSpec;
        // 全帧默认规格仅用于诊断；产面卡一律读自己槽的规格（见卡循环 slotGlass）。
        // 逐槽运行期覆盖：某槽的下层像素在本拍兑现不了时，就地降级为该槽的 WithoutBackdrop 形态。
        // 覆盖只影响本拍像素，不改变声明表（下一拍仍按原声明重试），也不会作废其余槽的成品。
        var slotOverrides = new Dictionary<string, SurfaceGlassSpec>(StringComparer.Ordinal);
        // 逐卡交付唯一实现（单卡与批量共用）：结算 / 槽禁用 / 回退重产 / 建面 / 缓存都在内部。
        var delivery = new SurfaceCardDelivery(
            backend, _cardFaces, assembly, degradations, slotOverrides, gather.Composition, input.Viewport);
        var glassSlotDisabled = 0;
        // 只有**玻璃槽**的缺面/叠入失败才归因于分层；非玻璃卡的瞬态缺面不得关闭全局分层（否则一张实心卡
        // 滚出窗口就会让后续所有玻璃卡退回窗口级页场）。
        var layeredGlassHoles = 0;
        var loopStartedMs = 0d;
        // 整窗体积并集（FaceId = 本帧可产体积卡的稠密下标：同代唯一、与卡一一对应）。
        var volumeUnion = SurfaceCompositionRoot.Mode.ProduceVolumes ? new List<VolumeModel>() : null;
        var volumeFaceId = 0;
        // 本帧板写入项（与体积并集同源：同一批卡、同一次 Collect；端口未装配 ⇒ 不收集）。
        var fieldCards = SurfaceCompositionRoot.Ports.Field is null ? null : new List<SurfaceFieldCard>();
        // 本帧光学场输入项（与体积并集同源；交接点未装配/本帧不产体积 ⇒ 不收集，走旧路径）。
        var opticalCards = SurfaceCompositionRoot.Mode.ProduceVolumes
                           && SurfaceCompositionRoot.Ports.Optical is not null
            ? new List<SurfaceOpticalCard>()
            : null;
        // 受保护区域（继承卡矩形）：继承卡不产体积，D≥2 覆写会把它的已烘面抹掉——必须随代次发布给求值端。
        var volumeProtected = SurfaceCompositionRoot.Mode.ProduceVolumes
            ? new List<SurfaceVolumeProtectedRegion>()
            : null;
        // 取消落账用的阶段位：合成被取消时，账上必须能看出**停在哪一段**（页场 / 逐卡 / 整批）。
        var composeStage = SurfaceFrameCardFailure.StageCardLoop;
        // 单卡失败 ⇒ Partial（micro 失败不升级为 macro 失败）；中止只来自 SurfaceFrameAbortCause。
        string? partialReason = null;
        try
        {
            loopStartedMs = composeClock.Elapsed.TotalMilliseconds;
            foreach (var card in ordered)
            {
                Interlocked.Increment(ref _cardCancelChecks);
                ct.ThrowIfCancellationRequested();

                var entry = gather.Decor.For(card.Key) ?? SurfaceDecorEntry.Missing(card.Key, card.MaterialSlot);
                // 本卡规格 = 自己槽的声明结果（混合帧里不同卡可以不同）；在 try 外取一次，
                // 使正常路径与异常兜底读的是同一份事实，且全帧只有这一处按槽取规格。
                var slotGlass = SlotSpecFor(plan, entry.MaterialSlot, slotOverrides);
                var slotUsesBackdrop = slotGlass.EmitsBackdrop;
                // 端口快照由本卡独占、卡末必释放（外层 finally 单一释放点，含 continue/异常路径）。
                SurfaceLowerLayerSnapshot? lowerSnapshot = null;

                // 单卡异常 ⇒ 该卡缺面 + Partial（两条通道同语义）：不否决整帧，也不改规格重跑。
                // 玻璃槽的「背板拿不到」不走本分支：那属于效果级失败，由下方就地禁用该槽处理。
                try
                {
                    if (entry.MissingDeclaration)
                    {
                        degradations.Add(SurfaceDegradation.Create(
                            SurfaceReason.DecorUndeclared, SurfaceDegradationStage.Declare,
                            SurfaceDegradationScope.Card, subject: card.Key));
                    }

                    // 嵌套/叶子：不产面（继承父面）——治层叠的唯一规则。
                    if (entry.Inherits)
                    {
                        faces[card.Key] = SurfaceCardFace.Inherit(card, entry);
                        // F0 影子：继承卡不产面，但仍须在账上可见（不参与绘制/缓存判定）。
                        SurfaceFramePlanShadow.RecordInherited(gather.Plan, card, entry, input.WindowId);
                        var inheritedBounds = SurfaceCardDelivery.FaceBoundsDipOf(card, null, input.Viewport);
                        // 继承卡也要进整帧指纹：遮挡关系改变像素，但无材质/光/裁片。
                        pixelInputs.Add(SurfaceCardDelivery.FaceFingerprint(
                            card, entry, null, null, false,
                            inheritedBounds, input.Backdrop, false, null, "inherit"));
                        // 像素来自父卡已烘面：登记为受保护区域，求值端据此拒绝与它相交的 D≥2 tile。
                        volumeProtected?.Add(new SurfaceVolumeProtectedRegion
                        {
                            MinXDip = inheritedBounds.Left,
                            MinYDip = inheritedBounds.Top,
                            MaxXDip = inheritedBounds.Right,
                            MaxYDip = inheritedBounds.Bottom,
                            Subject = card.Key,
                        });
                        continue;
                    }

                    // 整帧分母：只算真正产面的卡（继承卡不产面，不参与）。
                    renderableCards++;

                    // 光按卡片矩形**回采样**（锚点是屏幕固定 DIP）：窗口级光态已在窗口中心塌缩成单点，
                    // 直接复用会让所有卡片拿到同一份 Angle/Intensity/Specular。
                    // windowLight 已把「无光但要画玻璃」的帧合成为零光态，避免引擎逐卡因 light-unavailable 落回退。
                    var cardLight = ResolveCardLight(windowLight, input.Viewport, card);
                    // 逐面结论唯一读取面（不再 FindMaterial 后自判）：材质来自聚拢点，档位/降级同源。
                    var material = SurfaceFrameCompositionPlan.MaterialOf(gather, entry);

                    // 下层像素只经端口取得（带代次 / 裁剪 / 几何）；端口内部负责 Crop，效果不再自建。
                    Rectangle? clipDip = clipBounds.TryGetValue(card.Key, out var clipValue) ? clipValue : null;
                    lowerSnapshot = SnapshotLayered(
                        lowerLayers, card, material, input.Viewport, clipDip, degradations, out var cropDegraded);
                    var lowerBefore = 0;
                    var layerVersionOfCard = 0L;
                    if (layered)
                    {
                        lowerBefore = lowerKeys.Count;
                        layerVersionOfCard = lowerSnapshot?.Generation ?? 0L;
                        layerVersion = layerVersionOfCard;
                    }

                    // 声明要背板的槽在本拍拿不到下层像素 ⇒ 分两类处置：
                    //  - **供给失败**（来源不可用 / 建场失败）= 该槽的能力事实，就地禁用玻璃（规格降为 WithoutBackdrop）；
                    //  - **crop-empty**（整卡在窗口外）= 卡级缺口，不得升级成槽级覆盖：
                    //    否则一张滚出窗口的卡会让同槽所有可见卡一并失去玻璃（E4）。
                    var slotDisabledBeforeRender = false;
                    if (slotUsesBackdrop && cropDegraded is not null && !IsCropEmpty(cropDegraded.Value))
                    {
                        slotGlass = SurfaceCardDelivery.DisableSlot(
                            entry.MaterialSlot, slotGlass, material, card.Key,
                            cropDegraded.Value.Code.ToString(), slotOverrides, degradations);
                        slotUsesBackdrop = false;
                        glassSlotDisabled++;
                        slotDisabledBeforeRender = true;
                        lowerSnapshot?.Dispose();
                        lowerSnapshot = null;
                    }

                    var slotFacts = facts with { Glass = facts.Glass with { Spec = slotGlass } };
                    // 回退形态（槽已禁用 / 本卡无下层像素）不携带页场：与 TryRenderFallbackFace 的 Backdrop=null 同事实，
                    // 否则同一回退面会随页场版本失效，缓存命中率下降（E3）。
                    var noLowerPixels = slotDisabledBeforeRender || (slotUsesBackdrop && cropDegraded is not null);
                    // 玻璃规格只有逐槽解析一个来源（本卡读自己的槽，混合帧不共享单一规格）。
                    var request = new SurfaceBackendRequest(
                        card, entry, gather.Plan, cardLight, slotFacts, input.Viewport, gather.Budget,
                        noLowerPixels ? null : lowerSnapshot?.Frame ?? input.Backdrop,
                        input.WindowId, plans, _materials);
                    // 背板身份（验收旁路）：记录本卡实际交给着色器的来源/代次/尺寸/卡片相对原点（像素）。
                    acceptedBackdrops[card.Key] = DescribeAcceptedBackdrop(request.Backdrop, card, input.Viewport);

                    // F3-1 计划接管裁决（第一段：可证不可产面）：仅当「无材质 / 层栈为空」才建计划。
                    // 这两类旧路径同样写不出像素（后端 false 或空层栈），故跳过后端像素等价；其余情况仍走旧路径，
                    // 避免热路径每卡两次计划构建。计划构建失败 ⇒ TryPlanFace=null ⇒ 不改像素。
                    if ((material is null || material.Layers.Count == 0)
                        && SurfaceFramePlanShadow.TryPlanFace(request, gather.Composition) is { Steps.Count: 0 } plannedFace)
                    {
                        // 兜底已删除：无材质/空层栈不再产出空面继续（那会把「没有像素」伪装成「继承父面」）。
                        throw new InvalidOperationException(
                            $"surface-card-plan-no-steps: card={card.Key} slot={entry.MaterialSlot} reason={plannedFace.Reason}");
                    }

                    // 整窗表候选：与旁带同源装配（同一 Collect、同一「声明 → 体积」口径）。
                    // FaceId 由本处按卡赋稠密号；旁带不承载该字段（旁带内用 ItemIndex），两边不是同一个号。
                    if (volumeUnion is not null)
                    {
                        var collected = SurfaceEngineVolumes.Collect(request, material, volumeFaceId++);
                        volumeUnion.AddRange(collected.Volumes);
                        AddFieldCard(fieldCards, card, material, collected, slotGlass.Optics.Ior);
                        // 光学场与体积并集同源同拍：交接点只接收本帧卡，不自行读声明。
                        AddOpticalCards(opticalCards, card, material, collected, slotGlass);
                    }
                    // 本卡**实际**采样的 backdrop 由交付层结算（回退形态不带背板）。
                    var pointerTouched = PointerTouchesCard(card, material, gather, input.Viewport);

                    // 无分层 ⇒ 卡间无依赖：把渲染推迟到循环末尾的一次批量调用（裁片必为 null）。
                    if (pendingBatch is not null)
                    {
                        pendingBatch.Add(new PendingCard(
                            card, entry, cardLight, material, request, pointerTouched));
                        continue;
                    }

                    Bitmap? face = null;
                    string reason = string.Empty;

                    // 帧内不切后端（B3 / D-05 / E-07）：正常路径与回退重产一律请求同一后端。
                    // 交付语义（结算/复用/槽禁用/回退/建面/缓存）只在 SurfaceCardDelivery 一处。
                    try
                    {
                        cardsRendered++;
                        var engineStarted = composeClock.Elapsed.TotalMilliseconds;
                        var primaryRendered = backend.TryRender(
                            request, out face, out reason, out var absenceHint, out var faceReceipt);
                        cardsPrimaryMs += composeClock.Elapsed.TotalMilliseconds - engineStarted;

                        var faceStarted = composeClock.Elapsed.TotalMilliseconds;
                        var outcome = delivery.Commit(new SurfaceCardDeliveryJob(
                            card, entry, cardLight, material, request, slotGlass,
                            face, primaryRendered, reason, pointerTouched, layered,
                            lowerSnapshot is not null && !noLowerPixels,
                            DisableSlotOnFailure: slotUsesBackdrop,
                            AbsenceHint: absenceHint,
                            SlotAlreadyDisabled: slotDisabledBeforeRender
                                                  || slotOverrides.ContainsKey(entry.MaterialSlot),
                            Receipt: faceReceipt));
                        buildFaceMs += composeClock.Elapsed.TotalMilliseconds - faceStarted;

                        face = outcome.CardFace.Face;
                        slotGlass = outcome.Spec ?? slotGlass;
                        if (outcome.SlotDisabled)
                        {
                            slotUsesBackdrop = false;
                            glassSlotDisabled++;
                        }

                        faces[card.Key] = outcome.CardFace;
                        pixelInputs.Add(outcome.Inputs);
                    }
                    finally
                    {
                        // 后端同步消费完裁片才继续；快照本身由本卡外层 finally 统一释放。
                        MergeEngineDegradations(degradations);
                    }

                    // 渲染后叠入（无面 ⇒ 该层留缺口，其余层照常）。
                    var putSucceeded = false;
                    if (lowerLayers is not null)
                    {
                        if (face is null)
                        {
                            degradations.Add(SurfaceDegradation.Create(
                                SurfaceReason.LayeredBackdropHole, SurfaceDegradationStage.Layer,
                                SurfaceDegradationScope.Layer, subject: card.Key));
                            if (slotUsesBackdrop) layeredGlassHoles++;
                        }
                        else if (CommitLayered(lowerLayers, faces[card.Key], degradations))
                        {
                            putSucceeded = true;
                            lowerKeys.Add(card.Key);
                        }
                        else
                        {
                            // 叠入失败 = 后续卡的下层缺这一块，但本卡面本身有效：记账、继续，不作废整帧。
                            if (slotUsesBackdrop) layeredGlassHoles++;
                        }
                    }

                    if (layered)
                    {
                        // 正常变化只进帧末 summary；异常（裁片降级 / 无面 / 叠入失败）**不看签名是否变化**
                        // 都逐卡落盘：异常帧必须能定位到具体卡，哪怕它已连续多帧保持同一签名。
                        // W4：`folded` 只表示「折叠跳过」，不得同时表示「本卡没问题」——
                        // 一张走到了 CPU 回退的卡（有卡级降级）不是「无事发生」，但它也不值得逐帧刷一行独立行，
                        // 因此单列 degradedFolded 计数（见 summary），三种卡数相加恒等于 cards。
                        var degradedThisCard = HasCardDegradation(degradations, card.Key);
                        var abnormal = cropDegraded is not null || face is null || (composite is not null && !putSucceeded);
                        if (abnormal)
                        {
                            layerEmitted++;
                            Interlocked.Increment(ref _layerLinesEmitted);
                            var lower = new string[lowerBefore];
                            for (var i = 0; i < lowerBefore; i++) lower[i] = lowerKeys[i];
                            var crop = lowerSnapshot is null
                                ? Array.Empty<int>()
                                : new[]
                                {
                                    lowerSnapshot.CropPx.X, lowerSnapshot.CropPx.Y,
                                    lowerSnapshot.CropPx.Width, lowerSnapshot.CropPx.Height,
                                };
                            _log.Write("surface.backdrop.layer", new
                            {
                                window = input.WindowId,
                                card = card.Key,
                                depth = entry.Depth,
                                crop,
                                version = layerVersionOfCard,
                                lower,
                                lowerNonEmpty = lowerBefore,
                                degraded = cropDegraded?.Render() ?? string.Empty,
                            });
                        }
                        else if (degradedThisCard)
                        {
                            degradedFolded++;
                        }
                        else
                        {
                            layerFolded++;
                            Interlocked.Increment(ref _layerLinesFolded);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 单卡失败 ⇒ 该卡缺面 + Partial（其余卡照常交付），不否决整帧。
                    // 失败事实（阶段/卡/槽/类型/消息/栈）走唯一载体，原因文本只有一个拼装点。
                    NoteCardFailure(
                        ref partialReason, input.WindowId, SurfaceFrameCardFailure.StageCardLoop,
                        card.Key, entry.MaterialSlot, ex);
                    degradations.Add(SurfaceDegradation.Create(
                        SurfaceReason.CardFaceMissing, SurfaceDegradationStage.Compose,
                        SurfaceDegradationScope.Card, subject: card.Key));
                    continue;
                }
                finally
                {
                    // 快照的单一释放点：正常 / continue / 异常三条路径都不把裁片带出本卡。
                    lowerSnapshot?.Dispose();
                }
            }

            // 一次性批量产面：失败按卡归因（与单卡通道同语义）；玻璃槽失败 ⇒ 该槽就地禁用（不整拍作废）。
            cardLoopMs = composeClock.Elapsed.TotalMilliseconds - loopStartedMs;
            if (pendingBatch is { Count: > 0 })
            {
                var batchStartedMs = composeClock.Elapsed.TotalMilliseconds;
                cardsBatched = pendingBatch.Count;
                composeStage = SurfaceFrameCardFailure.StageBatch;
                FlushBatch(
                    pendingBatch, backend, delivery, faces, input.Viewport, ct,
                    pixelInputs, composeClock, ref cardsPrimaryMs, ref cardsRendered,
                    ref glassSlotDisabled, input.WindowId, degradations, ref partialReason);
                composeStage = SurfaceFrameCardFailure.StageCardLoop;
                batchMs = composeClock.Elapsed.TotalMilliseconds - batchStartedMs;
            }

        }
        catch (OperationCanceledException)
        {
            // 出口自己登记（取消不是「什么都没做」）：本拍合成被中止，开销 = 已付出的合成墙钟。
            AbandonBeat(beatAccount, composeStage, composeClock);
            throw;
        }
        finally
        {
            composite?.Dispose();
        }

        // 单卡失败在两条通道都落 Partial（见上方两个 catch）；本拍只有在完全没有成品时才由
        // SurfaceFrameComposeAttempt.Aborted（设备/宿主级）表达，入口处统一释放像素并抛一次。

        // 光学场：一次 CommitFrame 产出本帧唯一快照（唯一交接点）。
        // Hub 的 Fail 路径（CommitRejected / MaterialOpticsMissing / ResolutionOverflow）
        // 是装配 Bug 或解析过载 —— **不否决整帧**：记账后回退声明侧并集发布体积表
        // （与 OpticalCommitFailed 的既有语义一致；禁止静默降级为「无背板」而不记账）。
        // Hub 的 EmptyReason=NoCards/AllTransparent 是正常空帧，当前仍由 Hub 以 Ok=true 报告，
        // 不在本分支；PublishVolumeTableFromSnapshot 会早退。
        var opticalPort = SurfaceCompositionRoot.Ports.Optical;
        var opticalCommitted = false;
        if (opticalPort is not null && opticalCards is not null)
        {
            var commit = opticalPort.CommitFrame(
                opticalCards.ToArray(), System.Threading.Interlocked.Increment(ref _opticalFrameSeq));
            opticalCommitted = commit.Ok;

            // ---- 健康快照镜像（Commit 之后立即同步，Fail/Ok 两条路径都覆盖）----
            if (commit.Ok)
            {
                System.Threading.Interlocked.Increment(ref _opticalCommitOkFrames);
                if (commit.EmptyReason == SurfaceFieldEmptyReason.AllTransparent)
                    System.Threading.Interlocked.Increment(ref _opticalCommitAllTransparentFrames);
                System.Threading.Interlocked.Exchange(ref _opticalHubLastVersion, commit.Version);
                System.Threading.Interlocked.Exchange(ref _opticalHubLastCards, commit.Cards);
                System.Threading.Interlocked.Exchange(ref _opticalHubLastChangedCells, commit.ChangedCells);
            }
            else
            {
                System.Threading.Interlocked.Increment(ref _opticalCommitFailFrames);
                degradations.Add(SurfaceDegradation.Create(
                    SurfaceReason.OpticalCommitFailed,
                    SurfaceDegradationStage.Compose,
                    SurfaceDegradationScope.Frame,
                    detail: "optical-commit-failed:"
                            + (commit.ErrorCode is { Length: > 0 } code ? code : commit.EmptyReason.ToString())));
                // 本帧继续：下方按 opticalCommitted=false 走声明侧并集发布（体积仍可求值，只是不是快照派生）。
            }
        }

        // 整窗体积并集 → 建表并发布（唯一发布点；表内 VolumeId = 全序下标）。
        // 板写入与表发布同源同拍：先写板（本帧事实），再发布表（求值侧读同一帧）。
        WriteFieldCards(fieldCards, degradations);
        // 发布失败隔离：体积表/快照访问抛异常不穿透合成尝试（帧仍成品），但必须记账（NoSilentOutlet）。
        try
        {
            if (opticalCommitted)
            {
                // 体积表改由快照派生（快照是唯一运行期光学源；声明侧并集不再进像素路径）。
                PublishVolumeTableFromSnapshot(opticalPort!.Snapshot(), volumeProtected, facts, input.Viewport, degradations);
            }
            else
            {
                PublishVolumeTable(volumeUnion, volumeProtected, facts, input.Viewport, degradations);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            degradations.Add(SurfaceDegradation.Create(
                SurfaceReason.PortCallException,
                SurfaceDegradationStage.Compose,
                SurfaceDegradationScope.Frame,
                detail: "volume-publish:" + ex.GetType().Name));
        }

        // 本拍「谁产的像素」的唯一事实：分母 = 真正产面的卡（继承卡不产面）。
        // 引擎面 = 分母 − CPU 回退 − 未请求引擎 − 无面；整帧实心拍的卡全部计入「未请求引擎」。
        var producedFaces = 0;
        // 像素来源（回执）聚合：与缺面归因同一次遍历，不另扫一遍。
        var currentFaces = 0;
        var staleFaces = 0;
        var inheritedCards = 0;
        // 缺面环节分布与「缺面集合签名」：逐卡事实的唯一聚合点（与 faces 同一次遍历，不另扫一遍）。
        var absenceCounts = SurfaceFaceAbsenceCounts.Empty;
        ulong absenceSignature = 0UL;
        foreach (var face in faces.Values)
        {
            if (face.Inherited)
            {
                // 继承卡不产面：显式计入分母说明，而不是在循环里默默 continue。
                inheritedCards++;
                absenceCounts = absenceCounts.AddInheritedExcluded();
                continue;
            }

            if (face.Face is null)
            {
                // 上游环节缺失（不变量破损）⇒ 按原因显式补分类：五类之和恒等于缺面卡数，不允许静默漏算。
                var stage = face.Absence == SurfaceFaceAbsenceStage.Delivered
                    ? SurfaceFaceAbsence.Classify(face.AbsenceReason)
                    : face.Absence;
                absenceCounts = absenceCounts.Add(stage);
                if (face.AbsenceSlotDisabled) absenceCounts = absenceCounts.AddSlotDisabledCause();
                absenceSignature ^= SurfaceFaceAbsence.SignatureOf(face.Key, stage);
            }
            else
            {
                producedFaces++;
                if (face.PixelCurrent) currentFaces++;
                else staleFaces++;
            }
        }

        var pixelFacts = new SurfaceFramePixelFacts(producedFaces, currentFaces, staleFaces, inheritedCards);

        // 缺面总数唯一口径 = 五类之和：不再独立计数，结构上不可能与逐卡归因不等。
        var missingFaces = absenceCounts.Total;
        if (missingFaces > 0 && absenceSignature == 0UL) absenceSignature = 1UL;

        // R3 完整度（L2 §5.2）：无任何像素 ⇒ Absent（无图）；有卡缺面 ⇒ Degraded；其余 ⇒ Full。
        // 只按「本拍该产的面是否全部产出」单点判定；跳拍/阻断的「没有新像素」另由 Disposition 表达。
        var completeness = pageField is null && producedFaces == 0
            ? SurfaceFrameCompleteness.Absent
            : missingFaces > 0
                ? SurfaceFrameCompleteness.Degraded
                : SurfaceFrameCompleteness.Full;
        // 缺面重产预算由 SurfaceFrameRecoveryState 在帧末统一推进（见 ObserveFrame）。

        // CPU 主后端 = 本帧没有请求引擎：如实记入「未问」列，不从 engineFaces 里漏算。
        if (backend.Kind == SurfaceBackendKind.Cpu) shortCircuitedCards = renderableCards;
        var engineFaces = Math.Max(0, renderableCards - shortCircuitedCards - missingFaces);
        // CpuFallbackFaces 结构上恒 0（回退路径已删除）；字段保留以维持快照 schema。
        var faceSources = new SurfaceFaceSourceFacts(
            engineFaces, 0, shortCircuitedCards, missingFaces)
        {
            Absence = absenceCounts,
            MissingSignature = (long)absenceSignature,
        };

        var generation = Interlocked.Increment(ref _generation);
        var fingerprintStarted = composeClock.Elapsed.TotalMilliseconds;
        var fingerprint = FrameFingerprint(input, gather, pageField, pixelInputs, layered);
        fingerprintMs = composeClock.Elapsed.TotalMilliseconds - fingerprintStarted;
        var tailStartedMs = composeClock.Elapsed.TotalMilliseconds;
        // 计划段的排除集：SurfaceDegradation 是 readonly record struct，等值比较按（码, 主体, 细节），
        // 与 SurfaceDegradationSet.From 的去重口径同一个相等性；这里只是把线性扫描换成 O(1) 查找。
        var planRecordSet = new HashSet<SurfaceDegradation>(planRecords);
        // 验收落盘：与 glassSlots 同源（同一份计划 × 槽覆盖），不改变像素口径。
        var acceptanceSlots = BuildAcceptanceSlots(
            plan, ordered, gather, slotOverrides, backend.Kind, faces, acceptedBackdrops);
        var snapshot = new SurfaceFrameSnapshot(
            input.WindowId,
            generation,
            input.Viewport,
            gather.Light,
            facts,
            pageField,
            faces,
            SurfaceDegradationSet.From(degradations),
            fingerprint,
            Environment.TickCount64)
        {
            // 叠放顺序由本处唯一产出：下游（整窗合成/上屏）只按此表落笔，不另算排序、不用载体 z-order。
            OrderedKeys = ordered.Select(item => item.Key).ToArray(),
            ClipBounds = clipBounds,
            Pointer = gather.Pointer,
            AmbientEnabled = SurfaceAmbientScene.Enabled,
            QualityProfile = gather.Budget.Quality.ToString().ToLowerInvariant(),
            EngineReady = _backends.TryGetValue(SurfaceBackendKind.Engine, out var engineBackend)
                          && engineBackend.Status.IsReady,
            // 计划段 / 帧段的唯一划分点：计划记录已在上面落过，这里按引用集合排除（逐条 O(1)），
            // 不再对每一条做 planDegradations.Contains 的 23×N 线性扫描。
            PlanDegradations = SurfaceDegradationSet.From(planRecords),
            FrameDegradations = SurfaceDegradationSet.From(
                degradations.Where(item => !planRecordSet.Contains(item))),
            // 本拍像素来源（引擎 / CPU 回退 / 短路 / 无面）：尺寸槽限流导致的「双源交替」只能从这里判定。
            FaceSources = faceSources,
            // 验收落盘的逐卡语义事实：与 glassSlots 同源（同一份计划 × 槽覆盖），不改变像素口径。
            AcceptanceSlots = acceptanceSlots,
            // 像素来源（回执）聚合：本拍交给上屏的像素是否已赶上请求，由帧推进/跳过闸消费。
            PixelFacts = pixelFacts,
            // 页场身份（脏区判据）：页场位图每帧重建，引用不可比，版本可比。
            BackdropVersion = input.Backdrop?.Version ?? -1L,
            // R3 三面之二/之三（代次是主构造参数）：本拍刚产出的图 = 齐全度实判 + 当期（代次即最新）。
            Completeness = completeness,
            Currency = SurfaceFrameCurrency.Same,
        };

        // 唯一读面：本帧的板版本/签名/卡样本发布给三投影器（不产像素，只发布事实）。
        // 投影器读同一份 SurfaceFieldFrame；缺帧时显式回退，不各自重算。
        PublishSurfaceFieldFrame(input.WindowId, generation, fieldCards, faces, degradations);

        // 帧末一条 summary：逐卡行退出热路径后，本帧的逐卡行落盘/折叠效果全部由这一条承载。
        // `emitted` = 本帧实际落盘的逐卡行（仅异常卡），`folded` = 被折叠进本行的卡数。
        // **字段名用 folded 而不是 unchanged**：被折叠的条件是「本卡不异常」，与像素是否变化无关
        // （:593-623 对任何非异常卡无条件 +1）。要判「下层是否真变」必须另看裁片签名，不得复用本字段。
        if (layered)
        {
            // 变化才输出：同版本/同计数/同下层的帧不再每帧补一条同值 summary。
            // 判定唯一实现 = 发射闸的「变化必发」（windowMs=0 ⇒ 无窗口兜底）；本处只给指纹，不再自持签名字段。
            var summarySignature = string.Create(
                CultureInfo.InvariantCulture,
                $"{layerVersion}|{ordered.Count}|{layerEmitted}|{layerFolded}|{degradedFolded}|{lowerKeys.Count}");
            if (SurfaceLogEmission.ShouldEmitChanged(
                    SurfaceLogEmission.BackdropSummaryKey,
                    input.WindowId,
                    summarySignature,
                    windowMs: 0))
            {
                _log.Write("surface.backdrop.layer.summary", new
                {
                    window = input.WindowId,
                    frame = generation,
                    version = layerVersion,
                    cards = ordered.Count,
                    emitted = layerEmitted,
                    // 折叠跳过且**无卡级降级**的卡数（干净折叠）。
                    folded = layerFolded,
                    // 行被折叠、但本卡有卡级降级（CPU 回退/短路/无面/声明缺失…）的卡数。
                    // 与 emitted/folded 互补：emitted + folded + degradedFolded == cards，
                    // 除非该卡走了外层异常兜底（那条路径不进层计数，另见降级账）。
                    // 「引擎失败卡数」不要从这里反推——那是降级账里 CardFaceFallback 的分母。
                    degradedFolded,
                    lowerNonEmpty = lowerKeys.Count,
                });
            }
        }

        // A2 采样：首 3 帧必打；可见化字段（glass/quality/blur/backend/engineReady/ambient/degradations）
        // 任一变化必打；其余按 1s 兜底。B2/B3/B4 依赖 glass/quality/blur，三者始终在同一行里，抽样不影响判定。
        // 帧级清单取一次结构体：kinds 与 subjects 必须从**同一个实例**投影，不得各算一遍。
        var frameDegradations = snapshot.FrameDegradations;
        // 恢复信号唯一计算点（宿主不再从降级集合重算一遍）：页场不可用 / 玻璃槽不支持。
        var needsGlassRecovery =
            frameDegradations.ContainsKind(SurfaceReason.PageFieldUnavailable)
            || frameDegradations.ContainsKind(SurfaceReason.GlassUnsupported);
        // 恢复状态唯一推进点：槽禁用 / 缺面 / 分层失败 / 像素滞后同一帧同一处写入。
        _recovery.ObserveFrame(new SurfaceFrameRecoveryObservation(
            layered, glassSlotDisabled, layeredGlassHoles, missingFaces, needsGlassRecovery,
            pixelFacts.StaleFaces, faceSources.MissingSignature, Environment.TickCount64));
        // E1：`glass` 只回答「选层规格」，本字段回答「本帧实际兑现」。同帧有卡回退 CPU 时，
        // 两者必须能并存而不自相矛盾（T2 + cpu + optics=blur 才是像素真相）。
        var glassRealized = DescribeRealizedGlass(
            frameGlassTier, frameGlassRealizedSpec ?? gather.Facts?.Glass.Spec,
            backend.Kind, renderableCards, missingFaces, plan.WindowBackdrop.NeedsBackdropPixels);
        // 单字段兑现等级：让「声明档（glass）/ 兑现视图（glassRealized）/ 兑现等级」三者同源可判，
        // 不再需要读者从 backend/blur/降级条目自行推断本帧到底有没有玻璃像素。
        // 第二参数之后的 backdropPixelsWanted 是**窗口级裁决结果**（不是从档位/抑制位反推）：
        // 它为 false 时本帧按定义零玻璃像素 ⇒ 必须是 opaque，不能落到「缺交付表 ⇒ unknown」。
        var glassFidelity = FidelityOf(
            frameGlassTier, frameGlassRealizedSpec ?? gather.Facts?.Glass.Spec,
            backend.Kind, renderableCards, missingFaces, plan.WindowBackdrop.NeedsBackdropPixels);
        Volatile.Write(ref _lastGlassFidelity, glassFidelity);
        Volatile.Write(ref _lastMissingFaces, missingFaces);
        Volatile.Write(ref _lastFaceAbsence, faceSources.Absence.Render());
        // 合成 → 上屏的代次关联账：本代次进入未闭合集合，直到有「新像素上屏」或明确取代。
        SurfaceFrameGenerationLedger.NoteComposed(snapshot.WindowId, snapshot.Generation);
        // 逐槽结论（「走了哪条通道、开了哪几项光学」）：读本拍**实际**生效的逐槽规格
        // （声明计划 × 运行期槽覆盖），不是窗口代表规格。空/无产面槽 ⇒ "-"。
        var glassSlots = DescribeGlassSlots(plan, ordered, gather, slotOverrides, backend.Kind);
        // 窗口级背板三事实（本帧玻璃的唯一否决点）：与逐槽结论同源（同一次 Describe），
        // 但必须单列——逐槽只带合取后的布尔，读者无法回指是哪一项关掉了整窗玻璃。
        var glassBackdrop = DescribeWindowBackdrop(plan.WindowBackdrop, plan.WindowSpec);
        var composedSignature = (Quality: snapshot.QualityProfile,
                                 // 与打印字段**同源**：抽样键若仍按窗口档，逐卡降档的帧会被折叠掉，读者永远看不到那一行。
                                 Glass: frameGlassTier.ToString(),
                                 GlassRealized: glassRealized,
                                 GlassReason: frameGlassReason,
                                 GlassSlots: glassSlots,
                                 GlassBackdrop: glassBackdrop,
                                 Blur: gather.Facts?.Glass.Spec.SupportsBlur ?? false,
                                 EngineReady: snapshot.EngineReady,
                                 Backend: backend.Kind.ToString().ToLowerInvariant(),
                                 Ambient: snapshot.AmbientEnabled,
                                 // 证据域仍需总条数（TrySkipUnchanged 据它还原跳过拍），但它**不参与形状签名**。
                                 Degradations: snapshot.Degradations.Count,
                                 // 形状只取「有没有降级」：种类数（CountByKind.Count）与总条数一样，随卡集合 /
                                 // 引擎就绪逐帧在 1↔2 间抖动，进签名会让 10 s 心跳永不生效（实测 14 行 / 127 s）。
                                 // 种类明细仍由落盘行的 degradationKinds 承载，形状稳定不丢那条证据。
                                 HasDegradations: frameDegradations.Count > 0);
        // 形状签名 = 可见化**结构**（档 / 玻璃 / 原因 / 逐槽通道与光学 / 后端 / 环境 / 是否有降级），
        // 不含任何随卡集合或就绪状态抖动的计数（总条数、种类数）：把计数放进签名等于每帧一行。
        var composedState = string.Create(CultureInfo.InvariantCulture, $"{composedSignature.Quality}|{composedSignature.Glass}|{composedSignature.GlassRealized}|{composedSignature.GlassReason}|{composedSignature.GlassSlots}|{composedSignature.GlassBackdrop}|{composedSignature.Blur}|{composedSignature.EngineReady}|{composedSignature.Backend}|{composedSignature.Ambient}|{(composedSignature.HasDegradations ? "1" : "0")}");
        // 结论比较全部在闸内（SurfaceLogEmission.ConclusionBudgets）：同一结论复述不落行，也无心跳。
        if (SurfaceLogEmission.ShouldEmitOnConclusion(
                SurfaceLogEmission.FrameComposedKey,
                snapshot.WindowId,
                composedState))
        // 放行即更新「证据域」签名（TrySkipUnchanged 据它还原跳过拍的可见化字段）。
        {
            // 折叠数必须回填（theorems:TH-23）：判定式入口只回答「发不发」，取走折叠数的责任在调用点。
            // 此前只判不发账，「压了多少」永久悬空。
            var composedFolded = SurfaceLogEmission.ConsumeSuppressed(
                SurfaceLogEmission.FrameComposedKey, snapshot.WindowId);
            if (composedFolded > 0)
            {
                SurfaceLogEmission.ReportFolded(
                    snapshot.WindowId, SurfaceLogEmission.FrameComposedKey, composedFolded);
            }

            _lastComposedSignature = composedSignature;
            Interlocked.Increment(ref _composedLinesEmitted);
            _log.Write("surface.frame.composed", new
            {
                window = snapshot.WindowId,
                generation,
                cards = faces.Count,
                // 本帧实际后端（不是能力声明）：与 engineAvailable 是两个问题。
                frameBackend = backend.Kind.ToString().ToLowerInvariant(),
                ambient = snapshot.AmbientEnabled,
                quality = snapshot.QualityProfile,
                // 引擎后端是否就绪：可与 frameBackend=cpu 合法并存（就绪 ≠ 本帧走引擎）。
                engineAvailable = snapshot.EngineReady,
                degradations = frameDegradations.Count,
                // 降级分类基数（kind → 条目数）：只报总数时「多少条与材质相关」无法复算，任何拆分都只能是推算。
                degradationKinds = frameDegradations.RenderKinds(),
                // 主体清单压缩为「subjects=N + hash」：集合几乎不变、逐项内联占单行约 79% 字节且无判定力。
                // 模板占位符 degradationSubjects 不变（L2），只改值的形态；明细由 SurfaceDegradationSet.RenderSubjects 供报告使用。
                // subjects= 前缀是口径声明：degradations 是条目数，本字段是去重主体数，两者不得再以无名数字并列。
                degradationSubjects = frameDegradations.RenderSubjectsDigest(),
                // 玻璃选层可见化：帧合成是像素决策点，必须能直接看出**本帧实际**是否被钳到 Opaque。
                // 取值 = 窗口档与**参与玻璃判定的槽**的实际档取最严（卡循环累计，见 `frameGlassTier`；
                // 显式 NonGlass 的宿主壳/叶子不进集合）；原因与档同源，因此 `glass=Unsupported` 时
                // 能直接看到是哪张卡（哪个槽的裁决）让帧降的档。
                glass = frameGlassTier.ToString(),
                glassReason = frameGlassReason,
                // 声明档之外的**兑现视图**（`T2/cpu/optics=blur` 一类）：与 `glass` 同一行，
                // 但来源是逐卡实际后端 + 该后端的交付表，禁止再用声明档代表像素能力。
                glassRealized,
                // 兑现等级（exact / emulated / opaque / none / unknown）：本帧是否真的产出了玻璃像素。
                glassFidelity,
                // 像素来源（面回执聚合）：produced/current/stale/inherited。stale>0 = 本拍像素还来自上一拍提交，
                // 与 glassFidelity 不同源——后者答「规格兑现」，本字段答「这次交的像素属于哪次请求」。
                pixels = pixelFacts.Render(),
                // 逐槽结论：`<slot>:<T档>/<通道>/backdrop=<on|off>/optics=<blur+refract+dispersion|none|unknown>`；
                // 通道取本帧实际后端，光学项取该槽**实际生效**规格的兑现表（已含运行期槽禁用）。
                glassSlots,
                // 窗口级背板三事实（唯一否决点）：`needs=0` 即本帧全槽无玻璃像素的直接原因；
                // `suppressed`/`admission`/`stripped` 指向是哪一项把它关掉的（与 glassSlots 同源、不重算）。
                glassBackdrop,
                // 能力轴，**与 `glass` 不同源**：窗口声明是否支持模糊（不随逐卡钳制改变，B3 判据读的是「窗口本可模糊吗」）。
                // 因此 `glass=Unsupported, blur=true` 是合法且必须可读的组合：像素没走玻璃，但窗口本可模糊。
                blur = gather.Facts?.Glass.Spec.SupportsBlur ?? false,
                // 缺面归因（逐卡事实的聚合）：五类之和 == 缺面卡数；逐卡明细由 surface.face.absence 承载。
                faceAbsence = faceSources.Absence.Render(),
                // 缺面集合签名：恢复预算据此判定「集合是否变化」（有变化 = 有新的结算信息）。
                missingFaceSignature = faceSources.MissingSignature,
                // 采样折叠的帧数由 generation 的跳变体现（generation 单调）；不新增字段以免破坏既有 template→行匹配。
            });

            // 单源能力观测行（doc 01 M1）：把**本帧实际后端**与声明期准入/档位/逐效果同列输出，
            // 让「声明值」与「像素真相」在一行内可对拍；字段全部来自事实，无载体特例。
            if (gather.Facts?.Glass.Spec is { } capabilitySpec)
            {
                var effectsText = string.Join(",",
                    new[] { SurfaceGlassFeature.Blur, SurfaceGlassFeature.Refract, SurfaceGlassFeature.Dispersion }
                        .Select(feature => feature.ToString().ToLowerInvariant()
                            + ":" + (capabilitySpec.EffectActive(feature) ? "1" : "0")));
                var limiterText = "-";
                foreach (var effect in capabilitySpec.Effects)
                {
                    if (effect.Active || string.IsNullOrEmpty(effect.LimiterKey)) continue;
                    limiterText = effect.LimiterKey + "=" + effect.LimiterActual;
                    break;
                }

                if (limiterText == "-" && !string.IsNullOrEmpty(capabilitySpec.Reason))
                {
                    limiterText = capabilitySpec.Reason;
                }

                _log.Write("surface.capability", new
                {
                    window = snapshot.WindowId,
                    generation,
                    backend = backend.Kind.ToString().ToLowerInvariant(),
                    admission = capabilitySpec.Admission.ToString().ToLowerInvariant(),
                    identity = capabilitySpec.Identity.ToString(),
                    tier = SurfaceGlassDeliveryView.TierToken(capabilitySpec.Tier),
                    effects = effectsText,
                    limiter = limiterText,
                    ledger = string.Join(",", capabilitySpec.OpticsDegrades
                        .Select(degrade => degrade.Key + "=" + degrade.Actual)),
                });
            }

            // 逐卡缺面归因行：与 composed 行同一次放行（不按帧刷屏），每张缺面卡一行、字段可直接过滤。
            foreach (var face in faces.Values)
            {
                if (face.Inherited || face.Face is not null) continue;
                _log.Write("surface.face.absence", new
                {
                    window = snapshot.WindowId,
                    generation,
                    card = face.Key,
                    slot = face.AbsenceSlot,
                    stage = SurfaceFaceAbsence.StageCode(face.Absence),
                    reason = face.AbsenceReason,
                    // 正交事实：槽被禁用时上游 stage/reason 仍保留，本字段只回答「是否处于禁用槽」。
                    slotDisabled = face.AbsenceSlotDisabled,
                    backend = backend.Kind.ToString().ToLowerInvariant(),
                    material = face.MaterialId,
                    role = face.Role,
                    frameLayered = layered,
                });
            }
        }
        else
        {
            Interlocked.Increment(ref _composedLinesFolded);
        }

        // 合成分段计时：慢帧（≥1s）必打、首 3 帧必打，其余按 1s 采样——指针光开启后每次移动都可能合成，
        // 逐帧一条会放大日志。segmentsSumMs = **本方法内部各分段之和**（计时起点在 Compose 内部），
        // 不是「合成墙钟」；唯一墙钟字段是 frame.pipeline.timing 的 composeMs（包住整个 Compose 调用）。
        var segmentsMs = composeClock.Elapsed.TotalMilliseconds;
        tailMs = segmentsMs - tailStartedMs;
        residualMs = segmentsMs - prepMs - pageFieldMs - cardLoopMs - batchMs - fingerprintMs - tailMs;
        // B0 帧阶段账：Compose 墙钟/分配与降级原因分布（只记账，不参与任何合成分支）。
        var allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocAtStart;
        var allocKB = allocBytes / 1024;
        SurfaceFrameStageAccount.RecordCompose(
            input.WindowId, composeClock.Elapsed.TotalMilliseconds, allocBytes);
        foreach (var reason in frameDegradations.CountByKind)
        {
            SurfaceFrameStageAccount.RecordDegradation(input.WindowId, reason.Key.ToString(), reason.Value);
        }
        // 批量通道本帧是否启用（pendingBatch 只在「无分层 + 引擎后端 + 多卡 + 开关开」时非空）。
        // 「未启用」与「已启用但 0 卡」是两件事：前者显示 n/a，后者才显示实数。
        var batchEngaged = pendingBatch is not null;
        // 「未启用」输出 n/a（字符串），「已启用」保留数值类型与格式：两者在模板里同一占位符。
        object cardsBatchedField = batchEngaged ? cardsBatched : "n/a";
        object batchMsField = batchEngaged ? Math.Round(batchMs, 2) : "n/a";
        // 逐次合成样本与 surface.frame.compose.segments 是同一批数字（同一 composeClock、同一分段变量），
        // 不再各发一行：基线采集时（SURFACE_FRAME_SAMPLES=1）让 segments 逐帧必发，否则沿用既有首发/过阈节流。
        // 类别=首发或过阈必发：慢帧阈值、首发条数、兜底窗口均在 SurfaceLogEmission.ThresholdBudgets 声明，
        // 调用点只给实测值（不再写 `generation<=3 || segmentsMs>=SlowFrameMs` 这种入参布尔）。
        if (SurfaceFrameStageAccount.SamplesEnabled ||
            SurfaceLogEmission.ShouldEmitBurstOrThreshold(
                SurfaceLogEmission.FrameSegmentsKey,
                input.WindowId,
                segmentsMs))
        {
            _log.Write("surface.frame.compose.segments", new
            {
                window = input.WindowId,
                frame = generation,
                segmentsSumMs = Math.Round(segmentsMs, 2),
                pageMs = Math.Round(pageFieldMs, 2),
                // 主后端（Pick 选中）产面耗时：backend=cpu 时这是 CPU 产面成本，不是引擎成本 ⇒ 字段名不得叫 Engine。
                cardsPrimaryMs = Math.Round(cardsPrimaryMs, 2),
                cardsCpuMs = Math.Round(cardsCpuMs, 2),
                buildFaceMs = Math.Round(buildFaceMs, 2),
                fingerprintMs = Math.Round(fingerprintMs, 2),
                prepMs = Math.Round(prepMs, 2),
                cardLoopMs = Math.Round(cardLoopMs, 2),
                cardsRendered,
                cardsBatched = cardsBatchedField,
                batchMs = batchMsField,
                tailMs = Math.Round(tailMs, 2),
                residualMs = Math.Round(residualMs, 2),
                gc0 = GC.CollectionCount(0) - gc0AtStart,
                gc2 = GC.CollectionCount(2) - gc2AtStart,
                allocKB,
            });
        }

        // 前置闸状态每拍维护；键构造失败 ⇒ 置空，下一拍照旧算。
        // 页场开启时同样维护：页场光态已剥离指针成员（页场不落指针光斑），指针移动不再使页场失效，
        // 因此「介质 + 卡片集合」等价就是真的像素等价 —— 不再需要「页场一开就一律合成」。
        _lastComposeFingerprint = snapshot.Fingerprint;
        // 判据的比较基准必须取**本帧实际使用**的指针样本（合成入口对齐后的），不是聚拢样本。
        _lastComposedPointer = gather.Pointer;
        // 身份 = 命中集 + 交互相位：合成模式下 hover/down 没有平台像素，相位变化必须也能产新帧。
        _lastComposedHitToken = PointerIdentityToken(input, gather);
        _lastFaceSources = faceSources;
        // 退化帧不得被「等价」复用：页场该有却没有（引擎被配额挡/失败）、或有卡面留空
        // ⇒ 置空键，下一拍必然重试（否则缺失会一直停在屏上，直到别的输入变化）。
        var degradedFrame = (SurfaceAmbientScene.Enabled && pageField is null)
                            || (renderableCards > 0 && missingFaces > 0);
        _lastComposeGateKey = degradedFrame ? null : TryBuildGateKeys(input, gather);

        // 有卡失败但仍有成品 ⇒ Partial（macro 成功形态；失败卡由 degradation/PartialReason 可见化）。
        if (!string.IsNullOrEmpty(partialReason))
        {
            return SurfaceFrameComposeAttempt.Partial(
                partialReason, snapshot, glassSlotDisabled, faces, pageField, degradations);
        }

        return SurfaceFrameComposeAttempt.Completed(
            snapshot, glassSlotDisabled, faces, pageField, degradations);
    }

    /// <summary>
    /// 单卡失败的唯一登记点（单卡/批量两条通道共用）：首个失败定 Partial 原因，逐卡另落一条诊断。
    /// <para>为什么由首个失败定原因：一拍可能有多个失败卡，<c>Partial.Reason</c> 只能容纳一个事实；
    /// 取首个保证同一输入可复算（后写覆盖会让原因随卡序漂移），其余失败由 degradation 与诊断日志承载。</para>
    /// </summary>
    private void NoteCardFailure(
        ref string? partialReason, string windowId, string stage, string cardKey, string slot, Exception ex)
    {
        var failure = SurfaceFrameCardFailure.Capture(stage, cardKey, slot, ex);
        partialReason ??= failure.ToReasonText();
        ReportCardFailure(windowId, failure);
    }

    /// <summary>单卡失败诊断（同卡同阶段同异常类型在窗口内只带栈落一次；后续按 suppressed 计数）。</summary>
    private void ReportCardFailure(string windowId, in SurfaceFrameCardFailure failure)
    {
        if (!SurfaceLogEmission.ShouldEmit(CardFailureLogId, CardFailureWindowMs, failure.LogKey)) return;
        var suppressed = SurfaceLogEmission.ConsumeSuppressed(CardFailureLogId, failure.LogKey);
        _log.Write(CardFailureLogId, new
        {
            window = windowId,
            stage = failure.Stage,
            card = failure.CardKey,
            slot = failure.Slot,
            errorType = failure.ErrorType,
            message = failure.Message,
            stack = failure.Stack ?? "-",
            suppressed,
        });
    }

    /// <summary>单卡失败诊断键（新 msgId：既有 surface.refresh.failed 模板已发布，禁改其占位符）。</summary>
    private const string CardFailureLogId = "surface.refresh.failed.card";

    /// <summary>同失败键带栈的最小间隔（首帧带栈；同键后续只计数）。</summary>
    private const int CardFailureWindowMs = 600_000;

    /// <summary>批量通道的挂起卡（渲染上下文；仅无分层帧使用，裁片恒为 null）。</summary>
    private readonly record struct PendingCard(
        SurfaceCardGeometry Card,
        SurfaceDecorEntry Entry,
        SurfaceLightState? CardLight,
        ResolvedMaterial? Material,
        SurfaceBackendRequest Request,
        bool PointerTouched);
}
