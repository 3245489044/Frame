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

/// <summary>
/// 窗口帧组合器（**唯一生产合成入口**）：聚拢事实 → 整窗帧（页面场 + 每卡完整面 + 诊断）。
/// <para>同一帧只用一个后端；材质只从 <c>SurfacePlanBundle</c> 取；每卡规格来自自己槽的声明。
/// 需要背板的槽兑现失败 ⇒ **该槽就地禁用玻璃**（降为该槽材质的回退形态并记账），其余槽像素不变。</para>
/// <para>窗口级 face 缓存的唯一生产实现是 <see cref="SurfaceCardFaceCache"/>；
/// <see cref="Share.SurfacePaint.Composition.SurfaceComposer"/> 尚未接线，不得并行作为第二入口。</para>
/// </summary>
public sealed partial class SurfaceFrameComposer
{
    private readonly IReadOnlyDictionary<SurfaceBackendKind, ISurfaceRenderBackend> _backends;
    private readonly ISurfaceEventLog _log;
    private readonly ISurfacePresentationSource? _presentation;
    private readonly ISurfaceMaterialSource? _materials;
    private readonly ISurfaceHostFactSource? _facts;
    private readonly SurfaceCardFaceCache _cardFaces = new();
    private long _generation;

    /// <summary>
    /// 卡面缓存（R1 四元组键）：引擎未给面时优先复用同键好帧；未命中即失败（无 CPU 回退替身）。
    /// <para>复用/未命中/淘汰计数都在本实例上（<see cref="SurfaceCardFaceCache.Reuses"/> 等）：
    /// 稳态帧 <c>Reuses&gt;0</c> 即「未再重复产面」的可判证据。</para>
    /// </summary>
    public SurfaceCardFaceCache CardFaces => _cardFaces;

    /// <summary>
    /// 上一帧合成的可见化字段签名（**证据域**：<see cref="TrySkipUnchanged"/> 据它还原跳过拍的
    /// ambient/quality/engineReady；变化比较用于「字段变化必发」，节流状态本身在发射闸里）。
    /// <para><c>GlassBackdrop</c> 是窗口级「要不要背板」三事实的渲染串，与 <c>GlassSlots</c> 同为玻璃证据：
    /// 必须在签名里，否则「只有 needs/stripped 变、槽串没变」的帧会被判成同一帧而跳过，
    /// 而那一变正是「为什么没有玻璃像素」的答案。</para>
    /// </summary>
    private (string Quality, string Glass, string GlassRealized, string GlassReason, string GlassSlots, string GlassBackdrop, bool Blur, bool EngineReady, string Backend, bool Ambient, int Degradations, bool HasDegradations)?
        _lastComposedSignature;

    // ---- 可数判据（只增；测试/门禁直接读静态计数，不解析日志）----
    // 作用域：**进程级累计**（static，全部窗口 / 全部 SurfaceFrameComposer 实例共享同一组计数），
    // 不是每窗、不是每帧、也没有重置入口；要帧内值请读本帧返回值或实例字段，不要把这些计数当帧内量做差。
    private static long _pageFieldCancelChecks;
    private static long _cardCancelChecks;
    private static long _batchCancelChecks;

    /// <summary>帧恢复状态（跳过闸 / 缺面预算 / 分层退避）：唯一所有者。</summary>
    private readonly SurfaceFrameRecoveryState _recovery = new();

    /// <summary>页场前取消检查点被执行次数。**进程级累计（跨窗口共享，无重置入口）**，非每窗、非每帧。</summary>
    public static long PageFieldCancelChecks => Interlocked.Read(ref _pageFieldCancelChecks);

    /// <summary>逐卡取消检查点被执行次数（含继承卡）。**进程级累计（跨窗口共享，无重置入口）**。</summary>
    public static long CardCancelChecks => Interlocked.Read(ref _cardCancelChecks);

    /// <summary>批量通道内取消检查点被执行次数。**进程级累计（跨窗口共享，无重置入口）**。</summary>
    public static long BatchCancelChecks => Interlocked.Read(ref _batchCancelChecks);

    // ---- S2-2 前置闸：输入未变时跳过整帧合成（唯一路径；无运行期开关）----
    // 只在「上一次完整合成已产出的同口径廉价键」完全一致时跳过；任一量判不了 ⇒ 照旧算。
    private static long _composeForcedByMedium;
    private static long _composeForcedByCards;
    private static long _composeForcedByPointerCrossing;
    private static long _composeForcedByPointerHit;

    // ---- 前置闸的强制合成分因（只增；判据唯一实现 = SurfaceComposeNecessityCriterion）----
    /// <summary>因「介质参数变了」而必须重合成的次数（进程级累计）。</summary>
    public static long ComposeForcedByMedium => Interlocked.Read(ref _composeForcedByMedium);

    /// <summary>因「卡片集合变了」而必须重合成的次数（进程级累计）。</summary>
    public static long ComposeForcedByCards => Interlocked.Read(ref _composeForcedByCards);

    /// <summary>因「指针进出窗口」而必须重合成的次数（进程级累计）。</summary>
    public static long ComposeForcedByPointerCrossing
        => Interlocked.Read(ref _composeForcedByPointerCrossing);

    /// <summary>因「指针位移 ≥ 阈值且命中卡面」而必须重合成的次数（进程级累计）。</summary>
    public static long ComposeForcedByPointerHit => Interlocked.Read(ref _composeForcedByPointerHit);

    private static readonly IReadOnlyDictionary<string, SurfaceCardFace> EmptyCards =
        new Dictionary<string, SurfaceCardFace>(StringComparer.Ordinal);

    /// <summary>
    /// 前置闸的等价键（两段拆分）：<see cref="Medium"/> = 窗口级介质参数；
    /// <see cref="Cards"/> = 卡片集合（逐卡静态面指纹）。
    /// <para>拆成两段是为了让判据能给出**原因码**（介质 vs 卡片集合），而不是只知「键不等」。
    /// 指针位置**不进键**：它的失效面由 <see cref="SurfaceComposeNecessityCriterion"/> 单独判定
    /// （位移阈值 + 命中集），否则「指针在空白处移动」会被误判成必合成。</para>
    /// </summary>
    private readonly record struct ComposeGateKeys(string Medium, string Cards);

    /// <summary>上一次完整合成的等价键/指纹/证据（仅前置闸开启时维护；刷新路径按窗口串行，无并发写）。</summary>
    private ComposeGateKeys? _lastComposeGateKey;
    private string? _lastComposeFingerprint;

    /// <summary>上一次完整合成实际使用的指针样本（判据「位移阈值」的比较基准；被跳过时不更新）。</summary>
    private SurfacePointerState _lastComposedPointer;

    /// <summary>
    /// 上一次完整合成的**命中集令牌**（命中卡 key 按输入顺序用 ',' 连接；"-" = 未命中任何卡）。
    /// <para>命中集变化必须重合成：指针离开某张卡时位移可能不足阈值，但那张卡要回到无光斑状态。</para>
    /// </summary>
    private string _lastComposedHitToken = "-";

    /// <summary>上一次完整合成的卡面来源事实（跳过拍沿用，与指纹同一口径）。</summary>
    private SurfaceFaceSourceFacts _lastFaceSources;

    /// <summary>
    /// 上一拍有玻璃槽被逐槽禁用：该拍不得被前置闸跳过，
    /// 否则引擎/分层恢复后输入不变会一直停在禁用形态（跳过的不是同一份像素事实）。
    /// </summary>

    /// <summary>上一拍帧级降级里是否含「页场不可用 / 玻璃槽不支持」：交付侧据此补踢重采，
    /// 跳过闸据此拒绝跳过（否则补踢只得到一张被跳过的快照，gen 不推进，冷启动永远恢复不了）。</summary>

    /// <summary>
    /// 缺面重产预算：一次合成里仍有卡缺面时，允许后续 N 拍即便输入等价也重合成，
    /// 直到产齐或预算耗尽（防止结构性缺面导致无限重绘）。充足时归零 ⇒ 恢复既有「输入等价跳过」。
    /// </summary>

    /// <summary>缺面重产预算是否已耗尽：耗尽后停止强制重采（帧上仍保留 CardFaceMissing 记账，供定位放弃的卡）。</summary>

    // ---- 帧内不短路（逐槽声明）----
    // 旧「连续 N 卡未就绪 ⇒ 余下卡直接走 CPU」与批量探针信用已删除：那两条都会在本帧内制造
    // 「部分卡引擎、部分卡 CPU」的半玻璃帧。现在失败只走**逐槽禁用**（该槽按材质 fallback 产面）。

    /// <summary>
    /// 本实例当前的冷却帧数（**旧口径，保留以维持公共 API 基线**）。
    /// <para>冷却已改为时间制（见 <see cref="LayeredCooldownMs"/>），本成员返回同一冷却时长的毫秒数；新代码不得再按帧数理解它。</para>
    /// </summary>
    public int LayeredCooldownFrames => _recovery.Layered.CooldownMs;

    /// <summary>
    /// 本实例当前的冷却时长（毫秒，**实例级，非进程级计数**）：关闭分层后要多久才会再试探一次。
    /// <para>初始 2s，逐次翻倍，封顶 32s，与帧率无关；试探成功一次回落 2s。</para>
    /// </summary>
    public int LayeredCooldownMs => _recovery.Layered.CooldownMs;

    /// <summary>构造组合器（默认装配 CPU + 可选引擎后端）。</summary>
    /// <param name="engine">引擎帧端口（可空 ⇒ 只有 CPU 后端）。</param>
    /// <param name="log">事件日志端口（可空 ⇒ 静默）。</param>
    /// <param name="presentation">窗口级呈现设置源（null ⇒ 回落旧静态开关）。</param>
    /// <param name="materials">窗口级材质源（null ⇒ 回落进程级目录）。</param>
    /// <param name="facts">窗口级宿主事实源（null ⇒ 回落进程级事实）。</param>
    public SurfaceFrameComposer(
        ISurfaceEnginePort? engine, ISurfaceEventLog? log = null,
        ISurfacePresentationSource? presentation = null, ISurfaceMaterialSource? materials = null,
        ISurfaceHostFactSource? facts = null)
        : this(
            new CpuSurfaceBackend(),
            engine is null ? null : new EngineSurfaceBackend(engine, log, presentation),
            log,
            presentation,
            materials,
            facts)
    {
    }

    /// <summary>构造组合器（显式后端；测试/替换用）。</summary>
    /// <param name="cpu">CPU 后端（必填）。</param>
    /// <param name="engine">引擎后端（可空）。</param>
    /// <param name="log">事件日志端口。</param>
    /// <param name="presentation">窗口级呈现设置源（null ⇒ 回落旧静态开关）。</param>
    /// <param name="materials">窗口级材质源（null ⇒ 回落进程级目录）。</param>
    /// <param name="facts">窗口级宿主事实源（null ⇒ 回落进程级事实）。</param>
    public SurfaceFrameComposer(
        ISurfaceRenderBackend cpu, ISurfaceRenderBackend? engine, ISurfaceEventLog? log = null,
        ISurfacePresentationSource? presentation = null, ISurfaceMaterialSource? materials = null,
        ISurfaceHostFactSource? facts = null)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        _log = log ?? NullSurfaceEventLog.Instance;
        _presentation = presentation;
        _materials = materials;
        _facts = facts;
        var backends = new Dictionary<SurfaceBackendKind, ISurfaceRenderBackend>
        {
            [SurfaceBackendKind.Cpu] = cpu,
        };
        if (engine is not null) backends[SurfaceBackendKind.Engine] = engine;
        _backends = backends;
    }

    /// <summary>
    /// 整窗体积并集 → 求值表发布（唯一发布点；空并集也发布为 null 表，禁沿用上一代）。
    /// <para>σ 系数取声明 k（1/DIP）、入射正弦 0（屏面正视）、单带（多带预算门未接线）。</para>
    /// <para><b>不复静默</b>：要产体积却拿不到能收体积的帧源 = 配置自相矛盾，必须落一条降级（码
    /// <c>volume-frame-source-missing</c>）；只有 <c>ProduceVolumes=false</c>（并集为 null）才是「本帧不产」。</para>
    /// <para>σ 系数取声明 k（1/DIP）；入射正弦取<b>声明光方向在屏幕平面的分量</b>（见
    /// <see cref="SurfaceViewOptics.IncidentSinThetaOf"/>，无光场 ⇒ 0 = 正视）；单带（多带预算门未接线）。</para>
    /// </summary>
    /// <param name="union">整窗体积并集（null = 本帧不产体积，非错误）。</param>
    /// <param name="protectedRegions">继承卡矩形（求值端不得覆写的区域；null = 本帧不产体积）。</param>
    /// <param name="facts">帧事实（取声明光学）。</param>
    /// <param name="viewport">视口（DIP 换算与表尺寸）。</param>
    /// <param name="degradations">本帧降级清单（可见性唯一出口；本方法只追加，不清空）。</param>

    /// <summary>
    /// 组合一帧（可在后台线程执行；不触碰 Control）。
    /// <para>**逐槽声明 + 逐槽失败隔离**：每张卡的规格来自它自己的槽声明，混合是合法结果；
    /// 需要背板的槽在本拍拿不到下层像素（端口快照缺失 / 引擎未给面）时，**该槽就地降为材质的
    /// WithoutBackdrop 形态**并记账，其余槽与已产出的像素保持本拍成品。
    /// 只有非玻璃的帧级装配失败（光学提交等）才整帧 Aborted；玻璃失败绝不触发「改规格重跑」，
    /// 也不会让整窗停在上一帧（丢帧会触发呈现模型 legacy 迁移，表现为玻璃/无玻璃反复切换）。</para>
    /// </summary>
    /// <param name="input">窗口级输入（由 UI 线程采集）。</param>
    /// <param name="gather">本轮聚拢事实。</param>
    /// <param name="ct">取消令牌。</param>
    public SurfaceFrameSnapshot Compose(
        SurfaceFrameInput input, SurfaceGatherFrame gather, CancellationToken ct = default)
    {
        // 记账点覆盖全部出口：入口计数在第一句，正常/提前/异常三条出口由票据 Dispose 兜底
        // （不变式 Entries == Composed + Skipped + Aborted，见 SurfaceComposeLedger）。
        using var ticket = SurfaceComposeLedger.Enter();

        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(gather);

        // 指针采样时刻的**唯一定义处**：合成入口（像素生产前一刻）重新取样本，替换聚拢时的旧样本。
        // 旧口径「聚拢时采样」会把采集封送（既有实测 61.74–803.94ms）也算进光斑位置陈旧度；
        // 对齐后「交付位置」与「像素生产时刻」同一时刻（期望滞后 ≈ 一次合成 + 上屏）。
        gather = SurfacePointerComposeSample.Align(gather, input.Viewport);

        // S2-2 前置闸（入口最前）：输入的全部廉价量都与上一次完整合成一致 ⇒ 直接复用上一次指纹，
        // 不再付 Compose 的渲染/合成成本。判不了（页场/光态不同源/键构造失败）⇒ 落到下方照旧算。
        if (TrySkipUnchanged(input, gather, out var skipped))
        {
            ticket.Skipped();
            return skipped;
        }

        // F8：不在尝试前记账。成品帧才计 Composed；Aborted 由票据 Dispose 兜底记 Aborted。
        // 新 compose 帧边界：尺寸槽额度按帧重置（每槽每帧最多放 ≈ 回读 FIFO 深度张），
        // 让同尺寸多卡轮转提交/读取，避免一拍把整槽堆进深度为 2 的回读 FIFO 导致读不到。
        SurfaceEngineFramePump.BeginComposeFrame();

        // 效果失败不再整帧作废重跑：玻璃槽的失败在卡循环内就地降级为该槽的
        // `WithoutBackdrop` 形态并记账，其余槽与已产出的像素保持本拍成品。
        // M4：交付单账本（每次尝试恰落一档；异常路径也记 Aborted，恒等式不悬空）。
        var delivery = SurfaceFrameDeliveryLedger.Begin();
        SurfaceFrameComposeAttempt attempt;
        try
        {
            attempt = ComposeAttempt(input, gather, ct);
        }
        catch
        {
            SurfaceFrameDeliveryLedger.Record(in delivery, SurfaceFrameDeliveryKind.Aborted);
            throw;
        }

        if (attempt.Status == SurfaceFrameComposeStatus.Aborted)
        {
            // 设备/宿主级整帧失败：仍是帧级失败，但不走「改规格重跑」，
            // 因为重跑只会把同一装配错误再执行一遍。已产出的自有像素在这里统一释放。
            SurfaceFrameDeliveryLedger.Record(in delivery, SurfaceFrameDeliveryKind.Aborted);
            attempt.ReleaseUncommitted();
            throw new InvalidOperationException("surface-frame-aborted: " + attempt.Reason);
        }

        SurfaceFrameDeliveryLedger.Record(in delivery, attempt.Status == SurfaceFrameComposeStatus.Partial
            ? SurfaceFrameDeliveryKind.Partial
            : SurfaceFrameDeliveryKind.Delivered);
        ticket.Composed();
        return attempt.Snapshot;
    }

    /// <summary>兼容入口（无聚拢事实；显式降级为 CPU 路径）。</summary>
    /// <param name="input">窗口级输入。</param>
    /// <param name="ct">取消令牌。</param>
    public SurfaceFrameSnapshot Compose(SurfaceFrameInput input, CancellationToken ct = default)
        => Compose(input, SurfaceGatherFrame.Empty(input.Viewport) with
        {
            Light = input.Light,
            Pointer = input.Pointer,
        }, ct);

    /// <summary>
    /// 前置闸：本拍是否必须重新合成 —— 判据唯一实现 = <see cref="SurfaceComposeNecessityCriterion"/>。
    /// <para>旧口径「页场装饰开启 ⇒ 一律合成」已删除：页场光态剥离指针成员后（见
    /// <see cref="SurfacePointerComposeSample.WithoutPointer"/>），页场像素与指针位置无关，
    /// 「介质 + 卡片集合」等价即像素等价。</para>
    /// <para>「判不了」一律返回 false（照旧算）：光态与注册表不同源、键构造失败都不允许当成未变化。</para>
    /// </summary>
    private bool TrySkipUnchanged(
        SurfaceFrameInput input, SurfaceGatherFrame gather, out SurfaceFrameSnapshot snapshot)
    {
        snapshot = SurfaceFrameSnapshot.Empty;

        // 上一拍有玻璃槽被逐槽禁用：输入虽然没变，「能否兑现玻璃」可能已经变了
        //（引擎恢复/分层冷却到期），跳过会把禁用形态永久留在屏上。
        // 上一拍已真正兑现玻璃（exact/approx/blur）：不再为「槽禁用」强制重采，避免把 exact 刷成 none。
        // 但「已兑现玻璃」不等于「卡面覆盖齐全」：有缺面时一律不得跳过（缺面帧的输入等价 ≠ 像素等价），
        // 由恢复状态统一裁决（唯一所有者）；凭空造出推进拍由 SurfaceFrameAdvanceProtocol 负责。
        if (!_recovery.AdmitSkip(LastGlassFidelity)) return false;

        var previous = _lastComposeGateKey;
        var fingerprint = _lastComposeFingerprint;
        if (previous is null || fingerprint is null) return false;
        if (_lastComposedSignature is not { } evidence) return false;

        // 卡级光会回采样注册表 Current：与本轮光态不同源时，等价性判不了 ⇒ 照旧算。
        var published = SurfaceLightRegistry.Current;
        if (published is not null
            && (gather.Light is not { } windowLight || windowLight.LightSignature != published.StableSignature))
        {
            return false;
        }

        var keys = TryBuildGateKeys(input, gather);
        if (keys is not { } current) return false;

        // 判据输入只有五项：介质参数、卡片集合、指针进出、指针命中集、指针位移×命中集。
        // 指针位移的比较基准 = 上一次**完整合成实际使用**的样本（合成入口对齐后的），不是聚拢样本。
        var hitToken = PointerHitToken(input, gather);
        var identityToken = hitToken + "|" + PointerStateToken(input);
        var necessity = SurfaceComposeNecessityCriterion.Evaluate(
            mediumChanged: !string.Equals(previous.Value.Medium, current.Medium, StringComparison.Ordinal),
            cardSetChanged: !string.Equals(previous.Value.Cards, current.Cards, StringComparison.Ordinal),
            pointerInsideChanged: _lastComposedPointer.Inside != gather.Pointer.Inside,
            // 命中集与交互相位任一变化 ⇒ 必须合成（transparent 控件的 hover/down 只能经帧体现）。
            pointerHitSetChanged: !string.Equals(_lastComposedHitToken, identityToken, StringComparison.Ordinal),
            pointerMovedDips: SurfaceComposeNecessityCriterion.Distance(
                _lastComposedPointer.X, _lastComposedPointer.Y, gather.Pointer.X, gather.Pointer.Y),
            pointerTouchesAnyCard: !string.Equals(hitToken, "-", StringComparison.Ordinal));
        if (necessity.MustCompose)
        {
            switch (necessity.Cause)
            {
                case SurfaceComposeCause.Medium:
                    Interlocked.Increment(ref _composeForcedByMedium);
                    break;
                case SurfaceComposeCause.CardSet:
                    Interlocked.Increment(ref _composeForcedByCards);
                    break;
                case SurfaceComposeCause.PointerCrossing:
                    Interlocked.Increment(ref _composeForcedByPointerCrossing);
                    break;
                case SurfaceComposeCause.PointerHit:
                    Interlocked.Increment(ref _composeForcedByPointerHit);
                    break;
            }

            return false;
        }

        // 代次是「本帧是新帧」的唯一判据 ⇒ 跳过拍**不前进**代次：跳过没有产出任何新像素，
        // 若在此自增，本拍就会在「代次/新帧」上冒充一次合成（与 ComposeCalls 相反的第三本账）。
        var generation = Interlocked.Read(ref _generation);
        // 本拍跳过由入口票据记账（SurfaceComposeLedger.Skipped）——此处不再自增，避免第二本账。

        // 指纹/来源事实沿用上一次完整合成 ⇒ 渲染方按 Unchanged 丢弃，不会交付空帧；本快照不持有任何位图。
        snapshot = SurfaceFrameSnapshot.Empty with
        {
            WindowId = input.WindowId,
            Generation = generation,
            Viewport = input.Viewport,
            Light = gather.Light,
            Facts = gather.Facts,
            Cards = EmptyCards,
            Degradations = SurfaceDegradationSet.From(new[]
            {
                SurfaceDegradation.Create(
                    SurfaceReason.ComposeSkipped, SurfaceDegradationStage.Compose,
                    SurfaceDegradationScope.Window),
            }),
            Fingerprint = fingerprint,
            CreatedAtMs = Environment.TickCount64,
            Pointer = gather.Pointer,
            AmbientEnabled = evidence.Ambient,
            QualityProfile = evidence.Quality,
            EngineReady = evidence.EngineReady,
            FaceSources = _lastFaceSources,
            // 跳过拍沿用上一次完整合成的页场身份（本拍没有新像素）。
            BackdropVersion = input.Backdrop?.Version ?? -1L,
            // 显式标注「本拍是输入等价跳过」，不靠 HasContent=false 反推（阻断帧也是 false）。
            Disposition = SurfaceFrameDisposition.Unchanged,
        };
        return true;
    }

    /// <summary>
    /// 构造「参与输出」的等价键（**两段拆分**，判据据此给出原因码）：
    /// <para><c>Medium</c> = 窗口级介质参数；<c>Cards</c> = 卡片集合（逐卡静态面指纹）。</para>
    /// <para>覆盖 <see cref="FrameFingerprint"/> 的全部要素（指针位置除外）；任一要素取不到 ⇒ null（调用方照旧算）。
    /// 指针位置**不进键**：它由 <see cref="SurfaceComposeNecessityCriterion"/> 用「位移阈值 + 命中集」判定；
    /// 卡级一律用静态光令牌（<paramref name="pointerTouched"/> = false），否则指针在空白处移动会让键抖动。</para>
    /// </summary>
    private ComposeGateKeys? TryBuildGateKeys(SurfaceFrameInput input, SurfaceGatherFrame gather)
    {
        try
        {
            var facts = gather.Facts ?? SurfaceRenderFactsReader.Read(input.Backdrop, _facts);
            var engineReady = _backends.TryGetValue(SurfaceBackendKind.Engine, out var engine)
                              && engine.Status.IsReady;

            // 分层候选：本门在 layered 计算**之前**执行，键里必须携带「是否可能走分层」的开关。
            // 否则分层滞回单独翻转（其余字段不变）时键仍相等 ⇒ 跳过合成、复用带 FrameLayered=true 的旧指纹，
            // 而本帧实际应为 false。
            var layeredCandidate = _recovery.Layered.Admitted;

            var medium = new InputTokenWriter(512);
            medium.Text(input.WindowId);
            // 帧级视口字段必须与 SurfacePixelInputs.Frame/Materialize 的帧段同源：
            // HostWidth/HostHeight 决定页场尺寸，OffsetX/OffsetY 是控件在宿主内的切片原点，
            // 四者都进帧指纹。缺任意一个 ⇒ 只改该字段时闸键相等、跳过合成、复用旧帧。
            medium.Text(
                input.Viewport.Width + "x" + input.Viewport.Height
                + "@" + input.Viewport.Dpi
                + "/" + Fmt(input.Viewport.HostDpi)
                + "@" + Fmt(input.Viewport.HostOriginXDip) + "," + Fmt(input.Viewport.HostOriginYDip)
                + "/" + Fmt(input.Viewport.Scale)
                + "/host=" + input.Viewport.HostWidth + "x" + input.Viewport.HostHeight
                + "/offset=" + input.Viewport.OffsetX + "," + input.Viewport.OffsetY);
            medium.Text(gather.Light is { } windowLight ? windowLight.StaticCacheToken : "no-light");
            medium.Text(gather.Plan.ProfileId);
            medium.Int(gather.Plan.Degradations.Count);
            medium.Text(gather.Budget.Quality.ToString());
            medium.Text(gather.Composition.Mode.ToString());
            medium.Text((input.Backdrop is { } backdrop ? backdrop.Version : -1L).ToString(CultureInfo.InvariantCulture));
            // 光源身份已在上一段 `StaticCacheToken` 的 `S{LightSignature}` 里（= StableSignature），
            // 不再重复拼 `StableRevision`/`StableSignature`：同内容重发布不改变像素，也不应使键变化；
            // 区分度由 StaticCacheToken（Angle/Specular/Shadow/LightSignature）+ ProfileId/Quality/预算/事实保证，
            // 且 TrySkipUnchanged 已拒绝「光态与注册表不同源」的帧（窗口光签名必须等于 StableSignature）。
            // 帧证据口径（与 composed 行一致）+ 渲染口径（facts 可能由 backdrop 现算）都进键。
            medium.Text(SurfacePixelInputs.GlassTokenOf(facts.Glass.Spec));
            medium.Bool(engineReady);
            medium.Bool(layeredCandidate);
            // 页场装饰是否启用：开启/关闭都会改变输出像素（页场位图有无），必须作为介质参数入键；
            // 页场参数本身是安装期令牌（Configure 只由 Profile 安装触发，随之 glass/plan 键一起变）。
            medium.Bool(SurfaceAmbientScene.Enabled);
            // 卡片集合基数：增删卡必须重合成（逐卡段也能体现，但基数单独入键让「空集合→非空」也可判）。
            medium.Int(input.Cards.Count);

            // 卡级 backdrop 用窗口级实际值；卡级 layered 仍传 false（本门只做廉价前置闸，
            // 分层维度由上面的 layeredCandidate 与窗口级 backdrop/facts 覆盖）。
            var cards = new InputTokenWriter(1024);
            foreach (var card in input.Cards)
            {
                var entry = gather.Decor.For(card.Key) ?? SurfaceDecorEntry.Missing(card.Key, card.MaterialSlot);
                cards.Text(card.Key);
                if (entry.Inherits)
                {
                    cards.Text("inherit");
                    continue;
                }

                var cardLight = ResolveCardLight(gather.Light, input.Viewport, card);
                var material = SurfaceFrameCompositionPlan.MaterialOf(gather, entry);
                cards.Text(SurfaceCardDelivery.FaceFingerprint(
                    card, entry, cardLight, material,
                    pointerTouched: false,
                    SurfaceCardDelivery.FaceBoundsDipOf(card, material, input.Viewport), input.Backdrop, false,
                    facts.Glass.Spec, "pending").Token());
            }

            return new ComposeGateKeys(medium.ToString(), cards.ToString());
        }
        catch
        {
            // 判不了 ⇒ null（调用点照旧算），绝不把异常当成「未变化」。
            return null;
        }
    }

    private static string Fmt(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    /// <summary>
    /// 该卡外观是否含指针成员（**唯一判定点**：可见性守卫 + <see cref="SurfaceComposeNecessityCriterion.TouchesFace"/>）。
    /// <para>命中 ⇒ 指纹用动态令牌（指针位置变化必然重绘）；未命中 ⇒ 静态令牌（指针在别处移动不得使该卡失效）。</para>
    /// <para>逐个 pointer 发射体判定，与 <c>PointerToken</c> 取到的成员集合严格一致：
    /// 「判定用哪些、键就带哪些」。无 pointer 成员 ⇒ 不命中（此时键里也是 no-pointer）。
    /// </para>
    /// </summary>
    private static bool PointerTouchesCard(
        SurfaceCardGeometry card, ResolvedMaterial? material, SurfaceGatherFrame gather, SurfaceViewport viewport)
    {
        if (!SurfaceComposeNecessityCriterion.IsPointerActive(gather.Pointer, gather.Light)) return false;

        if (gather.Light is not { } lightState) return false;
        var emitters = lightState.Emitters;
        var face = SurfaceCardDelivery.FaceBoundsDipOf(card, material, viewport);
        for (var i = 0; i < emitters.Count; i++)
        {
            var emitter = emitters[i];
            if (SurfaceComposeNecessityCriterion.TouchesFace(face, viewport, in emitter)) return true;
        }

        return false;
    }

    /// <summary>
    /// 指针命中集令牌：命中卡 key 按输入顺序用 ',' 连接；未命中任何卡 ⇒ "-"。
    /// <para>唯一判定复用 <see cref="PointerTouchesCard"/>（同一实现 → 同一 <see cref="SurfacePointerInfluence.Touches"/>），
    /// 因此「判据说会变」与「卡级指纹说会变」不会出现两套答案。</para>
    /// </summary>
    private static string PointerHitToken(SurfaceFrameInput input, SurfaceGatherFrame gather)
    {
        if (!SurfaceComposeNecessityCriterion.IsPointerActive(gather.Pointer, gather.Light)) return "-";

        StringBuilder? hit = null;
        var cards = input.Cards;
        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            var entry = gather.Decor.For(card.Key) ?? SurfaceDecorEntry.Missing(card.Key, card.MaterialSlot);
            if (entry.Inherits) continue; // 继承卡不产面，指针不改它的像素
            var material = SurfaceFrameCompositionPlan.MaterialOf(gather, entry);
            if (!PointerTouchesCard(card, material, gather, input.Viewport)) continue;
            hit ??= new StringBuilder();
            if (hit.Length > 0) hit.Append(',');
            hit.Append(card.Key);
        }

        return hit?.ToString() ?? "-";
    }

    /// <summary>
    /// 指针身份令牌 = 命中集 + 交互相位（<c>hoverKey/down</c>）。
    /// <para>为什么相位必须入判据：合成模式下控件不自绘，平台 hover/press 不产生像素；
    /// 只有相位变化能产生新帧，悬停/按下才会被看见。相位按**控件矩形**判（命中语义），
    /// 与光斑按面矩形判（像素语义）是两件事，故不合并进 <see cref="PointerHitToken"/>。</para>
    /// </summary>
    private static string PointerIdentityToken(SurfaceFrameInput input, SurfaceGatherFrame gather)
        => PointerHitToken(input, gather) + "|" + PointerStateToken(input);

    /// <summary>
    /// 交互相位令牌：指针所在卡键 + 左键状态（窗口外 ⇒ <c>-</c>）。
    /// <para>取"最后一张包含该点的卡"= 声明序里最上层；不做 z 排序（输入期没有 OrderedKeys）。</para>
    /// </summary>
    private static string PointerStateToken(SurfaceFrameInput input)
    {
        var pointer = input.Pointer;
        if (!pointer.Inside) return "-";

        // 命中规则与宿主共用同一实现（SurfacePointerHitState）：三处各写一份会分叉。
        var key = SurfacePointerHitState.HoverKeyOf(SurfacePointerHitState.AreasOf(input.Cards), pointer);
        return (key ?? "-") + (pointer.Down ? "/down" : "/up");
    }

}

