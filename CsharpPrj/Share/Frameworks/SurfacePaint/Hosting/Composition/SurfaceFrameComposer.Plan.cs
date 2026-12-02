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
    /// 无光帧的**合成零光态**（仅在本帧确实要画玻璃时使用）：玻璃采样背板不依赖光，
    /// 因此「没有光」不得成为把玻璃槽降级成 CPU 实心面的理由。
    /// <para><see cref="SurfaceLightState.HasValue"/>=true 是引擎准入（<c>EngineSurfaceBackend.CanRender</c>）的前提；
    /// 强度/镜面为 0 只关闭受光项，不会伪造太阳；环境项保持类型默认值，避免无光时整面全黑。</para>
    /// </summary>
    private static readonly SurfaceLightState ZeroLight =
        new(135f, 0f, 0f) { HasValue = true, Specular = 0f };

    private static void PublishVolumeTable(
        List<VolumeModel>? union,
        List<SurfaceVolumeProtectedRegion>? protectedRegions,
        SurfaceRenderFacts facts,
        SurfaceViewport viewport,
        List<SurfaceDegradation> degradations)
    {
        // 开关关着 ⇒ 本帧不产体积（不是矛盾）。此时也不推进代次，行为与接线前逐位一致。
        if (union is null) return;

        PublishVolumeTableCore(union.ToArray(), protectedRegions, facts, viewport, degradations);
    }

    /// <summary>
    /// 快照派生的体积视图 → 求值表发布（与声明侧并集同一条核心，禁第二套发布逻辑）。
    /// <para>快照是唯一运行期光学源；体积表只是它的派生视图（§4.4）。</para>
    /// <para><b>空因早退</b>：当 Hub 明确给出「本帧没有可发布的光学体积」（NoCards / AllTransparent /
    /// BackendUnavailable / LegacyBackend）时，不再调用 <c>source.Publish</c> —— 等价于旧管线的
    /// 「本帧不产表」，避免把空快照当成「正常空集」落地。</para>
    /// </summary>
    private static void PublishVolumeTableFromSnapshot(
        ISurfaceOpticalField snapshot,
        List<SurfaceVolumeProtectedRegion>? protectedRegions,
        SurfaceRenderFacts facts,
        SurfaceViewport viewport,
        List<SurfaceDegradation> degradations)
    {
        switch (snapshot.EmptyReason)
        {
            case SurfaceFieldEmptyReason.NoCards:
            case SurfaceFieldEmptyReason.AllTransparent:
            case SurfaceFieldEmptyReason.BackendUnavailable:
            case SurfaceFieldEmptyReason.LegacyBackend:
                return;
        }

        PublishVolumeTableCore(snapshot.Volumes, protectedRegions, facts, viewport, degradations, snapshot.Version);
    }

    /// <summary>唯一发布体：体积视图 + 保护集 + 光学参数（含光学场代数） → 帧源代次。</summary>
    /// <param name="volumes">体积视图（ReadOnlySpan；由声明并集或快照派生）。</param>
    /// <param name="protectedRegions">继承卡矩形。</param>
    /// <param name="facts">帧事实。</param>
    /// <param name="viewport">视口。</param>
    /// <param name="degradations">本帧降级清单。</param>
    /// <param name="opticalVersion">
    /// 本代体积所属光学场快照代数（仅快照派生路径传入；声明并集 / 旧管线 / 旁带默认 -1）。
    /// </param>
    private static void PublishVolumeTableCore(
        ReadOnlySpan<VolumeModel> volumes,
        List<SurfaceVolumeProtectedRegion>? protectedRegions,
        SurfaceRenderFacts facts,
        SurfaceViewport viewport,
        List<SurfaceDegradation> degradations,
        long opticalVersion = -1)
    {
        if (SurfaceCompositionRoot.Ports.FrameSource is not SurfaceVolumeEvalFrameSource source)
        {
            // 只有「本帧该求值」的档位才需要一个收表方：PageField 档无人读表，纯旁带配置（WriteSideband）合法，
            // 此时不发布也不报。BakedFaces/Composite 档在 Configure 期已强制要求 FrameSource 非空，
            // 走到这里 = 注入的是别的实现（类型不符）——必须可见，不许静默空转。
            if (SurfaceCompositionRoot.Mode.ScreenEvalTier != SurfaceEvalDepthTier.PageField)
            {
                degradations.Add(SurfaceDegradation.Create(
                    SurfaceReason.VolumeFrameSourceMissing,
                    SurfaceDegradationStage.Compose,
                    SurfaceDegradationScope.Frame,
                    detail: "produce-volumes-without-frame-source"));
            }

            return;
        }

        // px→DIP 唯一换算 = UiScale（不再用 viewport.Scale 在调用点做除法）。
        var ui = UiScale.FromDpi(viewport.Dpi);
        var widthDip = ui.PxToDipRound(viewport.Width);
        var heightDip = ui.PxToDipRound(viewport.Height);
        if (widthDip <= 0 || heightDip <= 0) return;

        // 交叠是**风险**而非已发生：D≥2 tile 一覆写就会抹掉继承面。在这里先落一条可定位的码（逐继承卡一条），
        // 求值端再用同一份保护集拒绝该 tile（ProtectedRegionsOf）。
        if (protectedRegions is { Count: > 0 })
        {
            foreach (var region in protectedRegions)
            {
                var hits = 0;
                foreach (var volume in volumes)
                {
                    if (volume.IsIdentity) continue;
                    if (region.Intersects(volume)) hits++;
                }

                if (hits == 0) continue;
                degradations.Add(SurfaceDegradation.Create(
                    SurfaceReason.InheritedFaceUnderVolume,
                    SurfaceDegradationStage.Compose,
                    SurfaceDegradationScope.Card,
                    subject: region.Subject,
                    detail: hits.ToString(CultureInfo.InvariantCulture)));
            }
        }

        var parameters = new SurfaceEvalParameters(
            SurfaceViewOptics.IncidentSinThetaOf(facts.Light), facts.Glass.Spec.Optics.BlurPerDepth ?? 0f, 1)
        {
            // 旧管线（声明并集 / 旁带）不经过光学场：默认 -1；快照派生路径显式传入。
            OpticalVersion = opticalVersion,
        };
        // 空并集也发布：本代「不走体积路径」必须显式落成 null 表（不是沿用上一代）。
        source.Publish(volumes, widthDip, heightDip, parameters, protectedRegions);
    }

    /// <summary>
    /// 单卡 → 一条板写入项（一项/卡，不是一项/层）：矩形取该卡全部体积的并集，近端取最小、厚度取最大。
    /// <para>材质未声明板节点（<see cref="ResolvedMaterial.VoxelNode"/> 为空）⇒ 该卡不写板（显式跳过；
    /// 节点缺失属声明面配置问题，由声明门负责，不在帧循环里猜默认节点）。</para>
    /// </summary>
    /// <param name="sink">本帧写入项（null = 端口未装配）。</param>
    /// <param name="cardKey">卡键。</param>
    /// <param name="material">已解析材质。</param>
    /// <param name="collected">本卡体积（与并集同一次 Collect 的产物）。</param>
    /// <param name="ior">本卡声明折射率（<c>glass_ior</c>；未声明 = null；板写不消费，求值侧原样搬运）。</param>
    private static void AddFieldCard(
        List<SurfaceFieldCard>? sink, SurfaceCardGeometry card, ResolvedMaterial material,
        in CollectedVolumes collected, float? ior)
    {
        if (sink is null || material.VoxelNode.Length == 0) return;
        var volumes = collected.Volumes;
        if (volumes.Length == 0) return;

        // 矩形直接取卡几何（与 SurfaceEngineVolumes.Collect 的输入同源），
        // 不再从体积 min/max 重算一遍（同一事实两处推导 = 重复逻辑，R6）。
        var bounds = card.BoundsDip;
        if (!(bounds.Width > 0f) || !(bounds.Height > 0f)) return;

        var nearDepth = float.MaxValue;
        var thickness = 0f;
        var faceId = 0;
        for (var i = 0; i < volumes.Length; i++)
        {
            var volume = volumes[i];
            if (volume.NearDepthDip < nearDepth) nearDepth = volume.NearDepthDip;
            if (volume.ThicknessDip > thickness) thickness = volume.ThicknessDip;
            faceId = volume.FaceId;
        }

        if (nearDepth == float.MaxValue) return;
        sink.Add(new SurfaceFieldCard(
            card.Key, material.VoxelNode,
            bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, nearDepth, thickness, faceId, ior));
    }

    /// <summary>
    /// 单卡 → 光学场输入项（一项/层，与体积并集同一次 Collect）。
    /// <para>这里只搬运已解析事实：σ/厚度/Ior/染色来自体积，模糊/菲涅尔/色散来自本卡槽规格。
    /// 未声明的量原样传 <c>null</c>（由 Hub 判 <c>MaterialOpticsMissing</c>），禁在帧循环猜默认值。</para>
    /// </summary>
    private static void AddOpticalCards(
        List<SurfaceOpticalCard>? sink, SurfaceCardGeometry card, ResolvedMaterial material,
        in CollectedVolumes collected, SurfaceGlassSpec glass)
    {
        if (sink is null || collected.Volumes.Length == 0) return;

        var volumes = collected.Volumes;
        for (var i = 0; i < volumes.Length; i++)
        {
            var volume = volumes[i];
            // 恒等元（零厚或零消光）不进光学场：Hub 不参与积分，也让后续 M2 稀疏覆盖面对的都是真正的介质层。
            if (volume.IsIdentity) continue;
            sink.Add(new SurfaceOpticalCard(
                card.Key,
                material.VoxelNode,
                material.MaterialId,
                volume.MinXDip, volume.MinYDip, volume.MaxXDip, volume.MaxYDip,
                volume.NearDepthDip, volume.ThicknessDip, volume.CornerRadiusDip,
                volume.FaceId, volume.OrderedRank,
                volume.Ior,
                volume.Tint,
                volume.SigmaPerDip,
                glass.BlurSigma,
                glass.FresnelStrength,
                glass.Dispersion,
                volume.Policy));
        }
    }

    /// <summary>
    /// 发布本帧数据面（唯一写点）：板版本 + 卡样本；不复制像素、不重算光学。
    /// <para>只发布**有消费者的字段**：卡键 / 平均色（属性通道）/ 着色（CSS）/ 板版本（对拍）。
    /// 无面或继承卡**不发布样本**——宁可按「缺样本」可见化，也不用黑色冒充（AX.NoSilentOutlet）。</para>
    /// </summary>
    private static void PublishSurfaceFieldFrame(
        string windowId,
        long generation,
        List<SurfaceFieldCard>? cards,
        IReadOnlyDictionary<string, SurfaceCardFace> faces,
        List<SurfaceDegradation> degradations)
    {
        if (string.IsNullOrEmpty(windowId)) return;

        // 未写板 ⇒ null（禁压成 0：0 是合法版本号，会把「从没写过板」伪装成「版本 0」）。
        var boardVersion = BoardVersion;
        var samples = new List<SurfaceFieldCardSample>(cards?.Count ?? 0);

        if (cards is not null)
        {
            foreach (var card in cards)
            {
                // 继承卡/无面的卡：像素来自下层，本卡没有可投影的平均色 ⇒ 不发布样本。
                if (!faces.TryGetValue(card.CardKey, out var face)
                    || face.Inherited
                    || face.Face is not { Width: > 0, Height: > 0 } bitmap)
                {
                    continue;
                }

                // 平均色只采**卡内容区**：面 = 卡 + 2·pad（外阴影可达半径），整张位图的均值会被
                // pad/阴影带与相邻内容拉偏，属性面据此上色会与"控件背后的真实像素"不同源。
                // 内缩单源 = SurfaceFaceGeometry.PadOfFace（全仓唯一的"面−卡"减法）。
                var pad = SurfaceFaceGeometry.PadOfFace(bitmap.Size, face.Bounds.Size);
                var sample = pad.X > 0 || pad.Y > 0
                    ? new Rectangle(
                        pad.X, pad.Y,
                        Math.Max(1, bitmap.Width - pad.X * 2),
                        Math.Max(1, bitmap.Height - pad.Y * 2))
                    : new Rectangle(0, 0, bitmap.Width, bitmap.Height);
                if (!SurfaceRaster.TryAverageArgb(bitmap, sample, out var argb))
                {
                    continue;
                }

                var opaque = unchecked((int)0xFF000000) | (argb & 0x00FFFFFF);
                samples.Add(new SurfaceFieldCardSample(card.CardKey, opaque, opaque, boardVersion));
            }
        }

        // 发布面 = 组合根注入的同一实例（未装配 ⇒ 不发布；投影器按「无帧」可见化，禁伪造空帧）。
        // 发布失败隔离：异常不穿透合成尝试（帧仍成品），但必须记账。
        try
        {
            SurfaceCompositionRoot.Ports.FrameChannel?.Publish(windowId, new SurfaceFieldFrame
            {
                BoardVersion = boardVersion,
                FrameGeneration = generation,
                Cards = samples,
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            degradations.Add(SurfaceDegradation.Create(
                SurfaceReason.PortCallException, SurfaceDegradationStage.Compose,
                SurfaceDegradationScope.Frame,
                detail: "field-frame-publish:" + ex.GetType().Name));
        }
    }

    /// <summary>
    /// 本帧板写入的唯一调用点：按近端深度定层序后**整批**交端口；失败 ⇒ 落 <see cref="SurfaceReason.FieldWriteFailed"/>。
    /// <para>不阻断合成：像素仍由既有链产出；但「本帧板值不是本帧事实」必须可见。</para>
    /// </summary>
    /// <param name="cards">本帧写入项（null/空 ⇒ 无事可做）。</param>
    /// <param name="degradations">本帧降级清单（只追加）。</param>
    private static void WriteFieldCards(List<SurfaceFieldCard>? cards, List<SurfaceDegradation> degradations)
    {
        if (cards is null || cards.Count == 0) return;
        if (SurfaceCompositionRoot.Ports.Field is not { } port) return;

        // 近端（z 小）在前：板沿 +z 采样时先命中前面的卡；同深度按 FaceId 稳定。
        cards.Sort(static (left, right) =>
        {
            var byDepth = left.NearDepthDip.CompareTo(right.NearDepthDip);
            return byDepth != 0 ? byDepth : left.FaceId.CompareTo(right.FaceId);
        });

        bool written;
        try
        {
            written = port.TryWriteFrame(cards.ToArray());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 写入抛异常 = 本帧板值不成立；不穿透合成尝试（帧仍成品），但必须可见。
            degradations.Add(SurfaceDegradation.Create(
                SurfaceReason.FieldWriteFailed, SurfaceDegradationStage.Compose,
                SurfaceDegradationScope.Frame,
                detail: "field-write-failed:exception=" + ex.GetType().Name
                        + ":cards=" + cards.Count + ":first=" + cards[0].CardKey));
            return;
        }

        if (written)
        {
            // 四计数之三（boardWrites / boardVersion）：只由唯一写入口的统计推进；
            // 端口未实现统计接口 ⇒ 这三项保持「未发布」（不补 0，见 NoSilentOutlet）。
            if (port is ISurfaceFieldStatsSource source)
            {
                var stats = source.LastWrite;
                System.Threading.Interlocked.Increment(ref _boardWriteFrames);
                System.Threading.Interlocked.Add(ref _boardWriteCells, stats.Cells);
                System.Threading.Interlocked.Exchange(ref _boardLastBoardVersion, stats.BoardVersion);
            }

            return;
        }

        degradations.Add(SurfaceDegradation.Create(
            SurfaceReason.FieldWriteFailed, SurfaceDegradationStage.Compose,
            SurfaceDegradationScope.Frame,
            // CardKey 的消费点（归因）：失败必须能指认是哪张卡起的头，禁只报条数。
            detail: "field-write-failed:cards=" + cards.Count + ":first=" + cards[0].CardKey));
    }

    /// <summary>层序真值：装饰条目父链深度优先，采集期 <c>DepthHint</c> 兜底（两者一致时无差异）。</summary>
    /// <summary>
    /// 逐卡内容裁剪的**唯一实现**：父卡（有面角色）按 <c>gutter + 圆角</c> 内缩，子卡不得覆盖该边界。
    /// <para>祖先判定 = 几何包含 + 严格更小深度（结构事实）；不读控件树，也不依赖载体枚举顺序。</para>
    /// </summary>
    /// <param name="ordered">本帧卡片（已按深度/面积排序）。</param>
    /// <param name="gather">聚拢事实（角色/深度 + 令牌）。</param>
    /// <param name="viewport">窗口视口（DIP→像素）。</param>
    private static IReadOnlyDictionary<string, Rectangle> ComputeContentClips(
        IReadOnlyList<SurfaceCardGeometry> ordered, SurfaceGatherFrame gather, SurfaceViewport viewport)
    {
        var clips = new Dictionary<string, Rectangle>(StringComparer.Ordinal);
        if (ordered.Count < 2) return clips;

        // gutter/圆角与装饰层同一令牌源（SurfaceAmbientTokens）；未开装饰 ⇒ 无内缩需求。
        var ambient = SurfaceAmbientTokens.FromTokens(gather.Plan.Tokens);
        var inset = (int)Math.Round((ambient.Gutter + ambient.CornerRadius) * viewport.Scale);
        if (inset <= 0) return clips;

        foreach (var card in ordered)
        {
            var entry = gather.Decor.For(card.Key);
            if (entry is null) continue;

            SurfaceCardGeometry? parent = null;
            var parentDepth = -1;
            foreach (var candidate in ordered)
            {
                if (string.Equals(candidate.Key, card.Key, StringComparison.Ordinal)) continue;
                var other = gather.Decor.For(candidate.Key);
                if (other is null || other.Depth >= entry.Depth) continue;
                if (!SurfaceRolePolicy.ReservesContentInset(other.Role)) continue;
                if (!candidate.BoundsDip.Contains(card.BoundsDip)) continue;
                if (other.Depth <= parentDepth) continue;
                parent = candidate;
                parentDepth = other.Depth;
            }

            if (parent is null) continue;
            var content = parent.BoundsDip;
            content.Inflate(-inset, -inset);
            if (content.Width <= 0 || content.Height <= 0) continue;
            clips[card.Key] = content;
        }

        return clips;
    }

    private static int DepthOf(SurfaceGatherFrame gather, SurfaceCardGeometry card)
        => gather.Decor.For(card.Key)?.Depth ?? card.DepthHint;

    /// <summary>
    /// 本窗口跨帧复用的背景场（**持有权在本组合器**）：同一尺寸下每帧只做「按失效矩形复原」，
    /// 不再每帧 new 一张整窗位图 + 整窗清屏 + 整窗 Blit。尺寸/后端变化时替换。
    /// </summary>
    private SurfaceBackdropField? _backdropField;

    /// <summary>
    /// 按需创建分层累加器。**判据分两轴，且供给先于需求判定**：
    /// <list type="number">
    /// <item>供给轴（<see cref="SurfaceBackdropProvision.Evaluate"/>，无条件先读）：可用 / 进行中（第三态）/ 不可用。
    /// 只要供给被扣留就记账（码按供给态选，detail 带两轴），**与本帧是否需要背板无关** ——
    /// 因此不存在「因为不发射背板所以不检查背板」的短路，根因不会被自身后果遮蔽。</item>
    /// <item>需求轴（<see cref="SurfaceBackdropDemandRules.Of"/>，唯一实现、与引擎泵同一函数）：
    /// 档位放行（<c>EmitsBackdrop</c>）∧ 引擎载体。</item>
    /// <item>累加器闸门（**不是需求**）：滞回关闭 / <see cref="SurfaceLayerComposite.Enabled"/> 只决定
    /// 「本帧要不要建累加器」，不进需求判据（关闭时本帧仍可能需要背板像素，走窗口级背景）。</item>
    /// <item>滞回关闭（<c>_layeredDisabledByFallback</c>）与建场失败各自记账（<c>LayeredBackdropDegraded</c> / <c>LayeredBackdropException</c>）。</item>
    /// </list>
    /// </summary>
    private SurfaceLayerComposite? CreateComposite(
        SurfaceFrameInput input, SurfaceGlassSpec? spec, SurfaceBackendKind backendKind,
        List<SurfaceDegradation> degradations)
    {
        // 需求轴 / 供给轴 / 闸门的唯一策略实现；本方法只负责建场（策略与资源分离）。
        var admission = SurfaceLayerAdmissionRules.Evaluate(
            spec, backendKind, input.Backdrop, _recovery.Layered.Admitted, SurfaceLayerComposite.Enabled);
        if (admission.DegradationCode is { } code)
        {
            // 四态各有其码，**互不合并**：把「进行中 / 未请求」并进「不可用」，就是把「还没采到」「没人要」
            // 记成「没有能力」—— 这正是根因被自身后果遮蔽的机制。
            // 层次由 Stage/Scope 表达，不再另立「Layered*」同义码（同一状态两个名字 = 读者拿不到额外信息）。
            degradations.Add(SurfaceDegradation.Create(
                code, SurfaceDegradationStage.Layer, SurfaceDegradationScope.Window,
                detail: admission.DegradationDetail));
        }

        // 上一拍有玻璃槽失败（槽级禁用 / 玻璃槽缺面）⇒ 本帧起关闭分层（滞回见 SurfaceLayeredBackoff）。
        // 分层总开关 = 累加器闸门（不是需求）：关闭时本帧仍可能需要背板像素（窗口级背景的玻璃）。
        if (!admission.Build) return null;
        if (input.Backdrop is not { } backdrop) return null;

        try
        {
            // 复用只对 cache 后端成立（sparse/legacy 的像素语义不同，不能拿整窗累加画布替代）。
            var cacheMode = SurfaceLayerComposite.BackdropFieldBackend == "cache";
            if (!cacheMode)
            {
                _backdropField?.Dispose();
                _backdropField = null;
            }

            // 复用场先复位到「底图」：背景版本未变 ⇒ 只复原上一帧写过的卡矩形（增量），
            // 版本/尺寸变化 ⇒ 重建底图（整窗口径，但只在背景换帧时付一次）。
            if (cacheMode && !TryResetBackdropField(backdrop, out var fieldReason))
            {
                degradations.Add(SurfaceDegradation.Create(
                    SurfaceReason.LayeredBackdropDegraded, SurfaceDegradationStage.Layer,
                    SurfaceDegradationScope.Window, detail: "field:" + fieldReason));
                return null;
            }

            var composite = SurfaceLayerComposite.Create(
                backdrop, input.Viewport, cacheMode ? _backdropField : null, out var reason);
            if (composite is null)
            {
                degradations.Add(SurfaceDegradation.Create(
                    SurfaceReason.LayeredBackdropDegraded, SurfaceDegradationStage.Layer,
                    SurfaceDegradationScope.Window, detail: reason));
            }

            return composite;
        }
        catch (Exception ex)
        {
            // B 路径失败不得抛到调用方：整条退回窗口级背景。
            degradations.Add(SurfaceDegradation.Create(
                SurfaceReason.LayeredBackdropException, SurfaceDegradationStage.Layer,
                SurfaceDegradationScope.Window, detail: ex.GetType().Name));
            return null;
        }
    }

    /// <summary>
    /// 让本窗口的背景场进入「底图 + 零卡」状态：同尺寸复用，尺寸变化则重建（旧场释放）。
    /// <para>失败只影响分层（调用方退回窗口级背景），不抛异常。</para>
    /// </summary>
    private bool TryResetBackdropField(SurfaceTextureFrame background, out string reason)
    {
        reason = string.Empty;
        var source = background.Content as Bitmap;
        if (source is null)
        {
            reason = SurfaceReasonCode.Of(SurfaceReason.BaseNotBitmap);
            return false;
        }

        if (_backdropField is { } cached)
        {
            var size = cached.Size;
            if (size.Width == source.Width && size.Height == source.Height
                && cached.TryReset(background, out reason))
            {
                return true;
            }

            // 尺寸变化/场已失效：丢旧建新（尺寸只在窗口缩放时变，属正确性路径而非每帧路径）。
            cached.Dispose();
            _backdropField = null;
        }

        _backdropField = SurfaceBackdropField.Create(background, out reason);
        return _backdropField is not null;
    }
}
