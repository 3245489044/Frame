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
/// 窗口帧组合器（**唯一帧生产者**）：聚拢事实 → 整窗帧（页面场 + 每卡完整面 + 诊断）。
/// <para>同一帧只用一个后端；材质只从 <c>SurfacePlanBundle</c> 取；每卡规格来自自己槽的声明。
/// 需要背板的槽兑现失败 ⇒ **该槽就地禁用玻璃**（降为该槽材质的回退形态并记账），其余槽像素不变。</para>
/// </summary>
public sealed class SurfaceFrameComposer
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
    /// </summary>
    private (string Quality, string Glass, string GlassRealized, string GlassReason, bool Blur, bool EngineReady, string Backend, bool Ambient, int Degradations, bool HasDegradations)?
        _lastComposedSignature;

    private static long _layerLinesEmitted;
    private static long _layerLinesFolded;
    private static long _composedLinesEmitted;
    private static long _composedLinesFolded;

    // ---- 可数判据（只增；测试/门禁直接读静态计数，不解析日志）----
    // 作用域：**进程级累计**（static，全部窗口 / 全部 SurfaceFrameComposer 实例共享同一组计数），
    // 不是每窗、不是每帧、也没有重置入口；要帧内值请读本帧返回值或实例字段，不要把这些计数当帧内量做差。
    private static long _pageFieldCancelChecks;
    private static long _cardCancelChecks;
    private static long _batchCancelChecks;
    private static long _lightNullCpuPicks;
    private static long _layeredDisableTriggers;
    private static long _layeredFallbackRetries;
    private static long _engineReadbackNotReadyBeats;

    /// <summary>页场前取消检查点被执行次数。**进程级累计（跨窗口共享，无重置入口）**，非每窗、非每帧。</summary>
    public static long PageFieldCancelChecks => Interlocked.Read(ref _pageFieldCancelChecks);

    /// <summary>逐卡取消检查点被执行次数（含继承卡）。**进程级累计（跨窗口共享，无重置入口）**。</summary>
    public static long CardCancelChecks => Interlocked.Read(ref _cardCancelChecks);

    /// <summary>批量通道内取消检查点被执行次数。**进程级累计（跨窗口共享，无重置入口）**。</summary>
    public static long BatchCancelChecks => Interlocked.Read(ref _batchCancelChecks);

    /// <summary><see cref="Pick"/> 因 <c>gather.Light is null</c> 直落 CPU 的次数。**进程级累计（跨窗口共享）**。</summary>
    public static long LightNullCpuPicks => Interlocked.Read(ref _lightNullCpuPicks);

    /// <summary>分层被「整帧玻璃未兑现」关闭的次数（每次进入关闭期计 1 次）。**进程级累计（跨窗口共享）**。</summary>
    public static long LayeredDisableTriggers => Interlocked.Read(ref _layeredDisableTriggers);

    /// <summary>关闭期冷却满后重新试探分层的次数（试探帧再未兑现，冷却翻倍）。**进程级累计（跨窗口共享）**。</summary>
    public static long LayeredFallbackRetries => Interlocked.Read(ref _layeredFallbackRetries);

    /// <summary>
    /// 引擎调用返回「readback 未就绪」瞬态原因的**尝试**次数（<c>frame-not-ready</c> / <c>readback-backlogged</c>）。
    /// <para>**不是第二本账**：<see cref="SurfaceReason.CardFaceFallback"/> 记的是「结果（这张卡最终由 CPU 出图）」，
    /// 本计数记的是「原因（引擎这一拍为什么没给面）」。两者分母不同：CPU 也失败的卡只进本计数。</para>
    /// <para>**只统计请求过引擎的卡**：整帧实心拍（CPU 主后端）的原因码不是引擎返回值，因此不进本计数。</para>
    /// **进程级累计（跨窗口共享，无重置入口）**。
    /// </summary>
    public static long EngineReadbackNotReadyBeats => Interlocked.Read(ref _engineReadbackNotReadyBeats);

    /// <summary>
    /// 帧内换了后端的帧数（进程级累计）。修复后恒为 0：本帧后端在帧入口定稿，
    /// 任何一卡换后端都会记账（载体 = <see cref="SurfaceFrameAssembler.FramesWithBackendSwitch"/>）。
    /// <para>名称保留是为了既有诊断/门禁读取面不变；语义已从「短路卡数」改为「帧内后端切换帧数」。</para>
    /// </summary>
    public static long EngineShortCircuitCards => SurfaceFrameAssembler.FramesWithBackendSwitch;

    // ---- S2-2 前置闸：输入未变时跳过整帧合成（默认关；SURFACE_COMPOSE_SKIP_UNCHANGED=1/true/on 才生效）----
    // 只在「上一次完整合成已产出的同口径廉价键」完全一致时跳过；任一量判不了 ⇒ 照旧算。
    private static readonly bool ComposeSkipEnabled = ReadComposeSkipSwitch();

    private static long _composeForcedByMedium;
    private static long _composeForcedByCards;
    private static long _composeForcedByPointerCrossing;
    private static long _composeForcedByPointerHit;

    // ---- 引擎批量通道（默认开；SURFACE_ENGINE_BATCH=0/false/off 关闭）----
    // 仅「本帧无分层累加器」时生效：此时 20 卡共用同一背景、卡间无像素依赖，可合并成 1 次跨边界调用。
    // 分层生效（累加器非空）⇒ 卡 N 的裁片依赖卡 N−1 的面 ⇒ 必须逐卡；批量入口仍存在但每次只装 1 卡，
    // 只剩「命名段复用」收益，调用次数回落到 20（不是通用 20→1 优化）。
    private static readonly bool EngineBatchEnabled = ReadEngineBatchSwitch();
    private static long _batchFrames;
    private static long _batchBatchCards;

    /// <summary>本进程走批量通道的帧数（验收：分层关时应 ≈ 合成帧数）。</summary>
    public static long BatchFrames => Interlocked.Read(ref _batchFrames);

    /// <summary>本进程经批量通道提交的卡片数。</summary>
    public static long BatchBatchCards => Interlocked.Read(ref _batchBatchCards);

    /// <summary>本进程实际执行完整合成的次数（被前置闸跳过的帧不计；账本见 <see cref="SurfaceComposeLedger"/>）。</summary>
    public static long ComposeCalls => SurfaceComposeLedger.Composed;

    /// <summary>
    /// 最近一次完整合成的玻璃兑现等级：<c>exact</c> / <c>emulated</c> / <c>opaque</c> / <c>none</c> / <c>unknown</c>。
    /// <para>与 <c>glass</c>（声明档）不同源：只有本字段回答「本帧像素里到底有没有玻璃」。</para>
    /// </summary>
    public static string LastGlassFidelity => Volatile.Read(ref _lastGlassFidelity) ?? GlassFidelityUnknown;

    /// <summary>本进程被前置闸判定「输入未变」而跳过的合成次数。</summary>
    public static long ComposeSkips => SurfaceComposeLedger.Skipped;

    /// <summary>本进程进入合成入口的次数（= <see cref="ComposeCalls"/> + <see cref="ComposeSkips"/> + <see cref="ComposeAborted"/>）。</summary>
    public static long ComposeEntries => SurfaceComposeLedger.Entries;

    /// <summary>进入入口但未到任何记账点即退出的次数（异常/提前返回）：与「一次没被调用」据此可判。</summary>
    public static long ComposeAborted => SurfaceComposeLedger.Aborted;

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
    private bool _lastGlassSlotDisabled;

    // ---- 帧内不短路（逐槽声明）----
    // 旧「连续 N 卡未就绪 ⇒ 余下卡直接走 CPU」与批量探针信用已删除：那两条都会在本帧内制造
    // 「部分卡引擎、部分卡 CPU」的半玻璃帧。现在失败只走**逐槽禁用**（该槽按材质 fallback 产面）。

    /// <summary>
    /// 最近一次完整合成的玻璃兑现等级（唯一写入点 = 合成出口）：健康面/断言读它，不再从
    /// backend+blur+降级条数二次推断「本帧到底有没有玻璃像素」。
    /// </summary>
    private static string _lastGlassFidelity = GlassFidelityUnknown;

    /// <summary>
    /// 「从未合成 / 无证据」的唯一字面量来源 = <see cref="SurfaceGlassFidelityText.Unknown"/>。
    /// 字段初值与防御读共用，禁各处手写。
    /// </summary>
    public const string GlassFidelityUnknown = SurfaceGlassFidelityText.Unknown;

    /// <summary>合成过但本帧没有玻璃像素：与 <see cref="GlassFidelityUnknown"/> 分开。</summary>
    public const string GlassFidelityNone = SurfaceGlassFidelityText.None;

    /// <summary>
    /// 本拍合成失败（未产出像素）时落定兑现等级 = <see cref="GlassFidelityNone"/>。
    /// <para>唯一入口由合成失败出口调用：不落定就会残留上一次的等级，而 <c>unknown</c> 只应表示
    /// 「从未合成」，否则「合成过但失败」与「没跑过」不可区分，断言读到默认值必然恒红。</para>
    /// </summary>
    public static void RecordGlassFidelityNone() => Volatile.Write(ref _lastGlassFidelity, GlassFidelityNone);

    // ---- 分层开关的滞回参数（实例级，逐合成器独立；不是进程级计数）----

    /// <summary>
    /// 关分层后的初始冷却时长（毫秒）：一帧就自愈会在「分层载荷本身致回退」时逐帧开关；
    /// 2s 足够跨过引擎瞬态（首帧/重建/相机移动后的抖动），又不至于让恢复延迟成为可感卡顿。
    /// </summary>
    private const int LayeredFallbackCooldownMs = 2000;

    /// <summary>冷却翻倍的上限（毫秒）：持续失败时探测频率收敛到此，日志不再定频抖动。</summary>
    private const int LayeredFallbackMaxCooldownMs = 32000;

    /// <summary>
    /// 关闭期状态：上一拍出现玻璃槽失败或下层叠入空洞（本拍已逐槽回退，未丢帧）。
    /// <para>置位后 <see cref="CreateComposite"/> 直接返回 null；冷却到期后才允许试探（见 <see cref="_layeredCooldownUntil"/>）。</para>
    /// </summary>
    private bool _layeredDisabledByFallback;

    /// <summary>关闭期到期时刻（<see cref="Environment.TickCount64"/> 口径；当前时间到达即试探一次）。</summary>
    private long _layeredCooldownUntil;

    /// <summary>当前冷却时长（毫秒，实例级；试探帧再次未兑现 ⇒ 翻倍，封顶 <see cref="LayeredFallbackMaxCooldownMs"/>）。</summary>
    private int _layeredCooldownMs = LayeredFallbackCooldownMs;

    /// <summary>上一帧是否是「试探帧」（实例级）：为 true 时若本帧仍未兑现，冷却翻倍。</summary>
    private bool _layeredRetryInFlight;

    /// <summary>
    /// 本实例当前的冷却帧数（**旧口径，保留以维持公共 API 基线**）。
    /// <para>冷却已改为时间制（见 <see cref="LayeredCooldownMs"/>），本成员返回同一冷却时长的毫秒数；新代码不得再按帧数理解它。</para>
    /// </summary>
    public int LayeredCooldownFrames => _layeredCooldownMs;

    /// <summary>
    /// 本实例当前的冷却时长（毫秒，**实例级，非进程级计数**）：关闭分层后要多久才会再试探一次。
    /// <para>初始 2s，逐次翻倍，封顶 32s，与帧率无关；试探成功一次回落 2s。</para>
    /// </summary>
    public int LayeredCooldownMs => _layeredCooldownMs;


    private static bool ReadComposeSkipSwitch()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_COMPOSE_SKIP_UNCHANGED");
        // 默认开（S2-2 接线生效）：判不了/页场参与像素/光不同源时仍照旧算，不会跳过有像素变化的帧。
        // 只接受显式 0/false/off 关闭，避免「存在但永不生效」的死路径。
        if (string.IsNullOrEmpty(raw)) return true;
        return !(raw.Equals("0", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("off", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>批量通道开关：默认**开**（缺失批端口 ⇒ 逐卡；单卡失败 ⇒ CPU 回退；仅无分层帧生效）。</summary>
    private static bool ReadEngineBatchSwitch()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_ENGINE_BATCH");
        if (string.IsNullOrEmpty(raw)) return true;
        return !(raw.Equals("0", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("off", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>本进程累计实际落盘的 `surface.backdrop.layer` 行数（削减验收用；日志自身不能当证据）。</summary>
    public static long LayerLinesEmitted => Interlocked.Read(ref _layerLinesEmitted);

    /// <summary>本进程累计被聚合掉的 `surface.backdrop.layer` 行数（未调用 Logger 的次数）。</summary>
    public static long LayerLinesFolded => Interlocked.Read(ref _layerLinesFolded);

    /// <summary>本进程累计实际落盘的 `surface.frame.composed` 行数。</summary>
    public static long ComposedLinesEmitted => Interlocked.Read(ref _composedLinesEmitted);

    /// <summary>本进程累计被采样折叠的 `surface.frame.composed` 行数。</summary>
    public static long ComposedLinesFolded => Interlocked.Read(ref _composedLinesFolded);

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

    private static long _boardWriteFrames;
    private static long _boardWriteCells;
    private static long _boardLastBoardVersion = -1;

    /// <summary>光学场提交帧序号（进程内单调；同序号重放由 Hub 幂等去重）。</summary>
    private static long _opticalFrameSeq;

    // ---- 光学场健康快照计数（镜像自 Hub 最新 Commit；进程级累计，无重置入口）----
    private static long _opticalCommitOkFrames;
    private static long _opticalCommitFailFrames;
    private static long _opticalCommitAllTransparentFrames;
    private static long _opticalHubLastVersion = -1;
    private static long _opticalHubLastCards;
    private static long _opticalHubLastChangedCells;

    /// <summary>光学场 CommitFrame 成功帧数（累计）。</summary>
    public static long OpticalCommitOkFrames => System.Threading.Interlocked.Read(ref _opticalCommitOkFrames);

    /// <summary>光学场 CommitFrame 失败帧数（累计；Fail 全是装配 Bug/解析过载，零容忍）。</summary>
    public static long OpticalCommitFailFrames => System.Threading.Interlocked.Read(ref _opticalCommitFailFrames);

    /// <summary>光学场 CommitFrame 成功但全透明帧数（Hub 判 AllTransparent，本帧无介质）。</summary>
    public static long OpticalCommitAllTransparentFrames => System.Threading.Interlocked.Read(ref _opticalCommitAllTransparentFrames);

    /// <summary>Hub 最新快照版本（-1 = 本进程尚未成功 Commit 过）。</summary>
    public static long OpticalHubVersion => System.Threading.Interlocked.Read(ref _opticalHubLastVersion);

    /// <summary>Hub 最新快照的卡数。</summary>
    public static long OpticalHubCards => System.Threading.Interlocked.Read(ref _opticalHubLastCards);

    /// <summary>Hub 最新 Commit 的 ChangedCells（变化卡数，含长度差）。</summary>
    public static long OpticalHubChangedCells => System.Threading.Interlocked.Read(ref _opticalHubLastChangedCells);

    /// <summary>成功写板的帧数（累计；健康快照 <c>boardWriteFrames</c> 的唯一来源）。</summary>
    public static long BoardWriteFrames => System.Threading.Interlocked.Read(ref _boardWriteFrames);

    /// <summary>累计写入的板格数（健康快照 <c>boardWriteCells</c> 的唯一来源）。</summary>
    public static long BoardWriteCells => System.Threading.Interlocked.Read(ref _boardWriteCells);

    /// <summary>最近一次成功写板后的板版本；<c>null</c> = 本进程从未成功写板（不与 0 混同）。</summary>
    public static long? BoardVersion
    {
        get
        {
            var version = System.Threading.Interlocked.Read(ref _boardLastBoardVersion);
            return version < 0 ? null : version;
        }
    }

    /// <summary>
    /// 卡 → 已解析材质（逐面结论的**唯一读取面**）。
    /// <para>合成循环 / 合成门键 / 指针命中三处输入集合完全相同（同一 <c>gather</c> + 同一 <c>entry</c>），
    /// 故三处共用本表达式；若将来某处改用别的输入面，必须先登记 cross-ref，禁在本处加分支。</para>
    /// </summary>
    private static ResolvedMaterial? MaterialOf(SurfaceGatherFrame gather, SurfaceDecorEntry entry)
        => gather.Plan.FaceResolutions.Of(entry.MaterialSlot)?.Source;

    /// <summary>
    /// 发布本帧数据面（唯一写点）：板版本 + 卡样本；不复制像素、不重算光学。
    /// <para>只发布**有消费者的字段**：卡键 / 平均色（属性通道）/ 着色（CSS）/ 板版本（对拍）。
    /// 无面或继承卡**不发布样本**——宁可按「缺样本」可见化，也不用黑色冒充（AX.NoSilentOutlet）。</para>
    /// </summary>
    private static void PublishSurfaceFieldFrame(
        string windowId,
        long generation,
        List<SurfaceFieldCard>? cards,
        IReadOnlyDictionary<string, SurfaceCardFace> faces)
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
        SurfaceCompositionRoot.Ports.FrameChannel?.Publish(windowId, new SurfaceFieldFrame
        {
            BoardVersion = boardVersion,
            FrameGeneration = generation,
            Cards = samples,
        });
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

        if (port.TryWriteFrame(cards.ToArray()))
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

        ticket.Composed();

        // 效果失败不再整帧作废重跑：玻璃槽的失败在卡循环内就地降级为该槽的
        // `WithoutBackdrop` 形态并记账，其余槽与已产出的像素保持本拍成品。
        var attempt = ComposeAttempt(input, gather, ct);
        if (attempt.Aborted)
        {
            // 非玻璃的整帧失败（如光学提交装配 Bug）：仍是帧级失败，但不走「改规格重跑」，
            // 因为重跑只会把同一装配错误再执行一遍。
            attempt.DisposeUncommitted();
            throw new InvalidOperationException("surface-frame-aborted: " + attempt.Reason);
        }

        _lastGlassSlotDisabled = attempt.GlassSlotDisabled > 0;
        return attempt.Snapshot;
    }

    /// <summary>
    /// 一次合成尝试（账本/前置闸之外的**全部**工作）：本帧逐槽规格 + 产面 + 收尾。
    /// <para>本帧后端由前置闸一次性选定；失败只在**槽级**就地降级（该槽改用材质声明的回退形态），
    /// 不再整帧换后端重跑。</para>
    /// </summary>
    private ComposeAttemptResult ComposeAttempt(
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

        var picked = Pick(gather.Composition, gather.Budget, gather.Light);
        // **整帧唯一解析**：本帧只解析一次逐槽声明计划；之后每张卡只读自己槽的规格。
        var plan = PlanFrameSpecs(gather, ordered, picked);
        var backend = plan.Backend;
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
        var pendingBatch = EngineBatchEnabled
                           && composite is null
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
        var composeStage = "card-loop";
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

                // 单卡异常 = 整拍失败（带卡键归因）：本层不再「留空面继续」——空面会让整帧出现半玻璃半实心。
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
                        var inheritedBounds = FaceBoundsDipOf(card, null, input.Viewport);
                        // 继承卡也要进整帧指纹：遮挡关系改变像素，但无材质/光/裁片。
                        pixelInputs.Add(FaceFingerprint(
                            card, entry, null, null, false,
                            inheritedBounds, input.Backdrop, layered, null, "inherit"));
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
                    var cardLight = ResolveCardLight(gather.Light, input.Viewport, card);
                    // 逐面结论唯一读取面（不再 FindMaterial 后自判）：材质来自聚拢点，档位/降级同源。
                    var material = MaterialOf(gather, entry);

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
                        slotGlass = DisableGlassSlot(
                            entry.MaterialSlot, slotGlass, material, card.Key,
                            cropDegraded.Value.Code.ToString(), slotOverrides, degradations);
                        slotUsesBackdrop = false;
                        glassSlotDisabled++;
                        slotDisabledBeforeRender = true;
                        lowerSnapshot?.Dispose();
                        lowerSnapshot = null;
                    }

                    var slotGlassToken = SurfacePixelInputs.GlassTokenOf(slotGlass);
                    var slotFacts = facts with { Glass = facts.Glass with { Spec = slotGlass } };
                    // 回退形态（槽已禁用 / 本卡无下层像素）不携带页场：与 TryRenderFallbackFace 的 Backdrop=null 同事实，
                    // 否则同一回退面会随页场版本失效，缓存命中率下降（E3）。
                    var noLowerPixels = slotDisabledBeforeRender || (slotUsesBackdrop && cropDegraded is not null);
                    // 玻璃规格只有逐槽解析一个来源（本卡读自己的槽，混合帧不共享单一规格）。
                    var request = new SurfaceBackendRequest(
                        card, entry, gather.Plan, cardLight, slotFacts, input.Viewport, gather.Budget,
                        noLowerPixels ? null : lowerSnapshot?.Frame ?? input.Backdrop,
                        input.WindowId, plans, _materials);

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
                    // 本卡**实际**采样的 backdrop（引擎用请求里的，CPU 回退可能换成窗口背景）。
                    var usedBackdrop = request.Backdrop;
                    var pointerTouched = PointerTouchesCard(card, material, gather, input.Viewport);
                    // R1：四元组键（分层帧不给键：面含前序卡裁片，跨帧复用会粘旧像素）。
                    var faceKey = layered ? (SurfaceCardFaceCache.Key?)null : CardFaceKeyOf(
                        card.Key, card, material, cardLight, pointerTouched, input.Viewport,
                        gather.Composition, request.Backdrop, slotGlassToken);

                    // 无分层 ⇒ 卡间无依赖：把渲染推迟到循环末尾的一次批量调用（裁片必为 null）。
                    if (pendingBatch is not null)
                    {
                        pendingBatch.Add(new PendingCard(
                            card, entry, cardLight, material, request, pointerTouched));
                        continue;
                    }

                    Bitmap? face = null;
                    string reason = string.Empty;
                    var rendered = false;
                    var renderedKind = backend.Kind;
                    // 复用命中（R1）：try 内由 SettleCardFace 给出，出 try 后用于「克隆面归帧库释放」。
                    var faceReused = false;

                    // 帧内不切后端（B3 / D-05 / E-07）：正常路径与回退重产一律请求同一后端。
                    // 玻璃槽被禁用后仍用回退规格产面；同一后端再失败即留缺口，不改打 CPU（E1）。
                    try
                    {
                        cardsRendered++;
                        var engineStarted = composeClock.Elapsed.TotalMilliseconds;
                        rendered = backend.TryRender(request, out face, out reason);

                        cardsPrimaryMs += composeClock.Elapsed.TotalMilliseconds - engineStarted;
                        renderedKind = backend.Kind;

                        // 回退/归因骨架单源（与批量共用）。
                        var settled = SettleCardFace(
                            request, face, rendered, reason, renderedKind,
                            degradations, slotGlass, card.Key, entry.MaterialSlot,
                            gather.Composition, reuseKey: faceKey);
                        face = settled.Face;
                        rendered = settled.Rendered;
                        renderedKind = settled.Kind;
                        usedBackdrop = settled.UsedBackdrop;
                        // 帧内后端一致性（B3 判据载体）：后端被换掉 ⇒ 记账；引擎未给面 ⇒ 降级计数。
                        if (settled.Kind != assembly.Backend) assembly.NoteBackendSwitch();
                        if (!settled.Rendered) assembly.NoteFallback();
                        faceReused = settled.Reused;

                        if (slotUsesBackdrop && !settled.Rendered)
                        {
                            // 该槽就地禁用玻璃：规格降为回退形态并用它重产这一张卡。
                            // 只有该卡重产也失败时才留空面（记账，不否决整帧）。
                            slotGlass = DisableGlassSlot(
                                entry.MaterialSlot, slotGlass, material, card.Key,
                                string.IsNullOrEmpty(reason) ? "engine-no-face" : reason,
                                slotOverrides, degradations);
                            slotUsesBackdrop = false;
                            glassSlotDisabled++;
                            faceReused = false;
                            faceKey = null;
                            rendered = TryRenderFallbackFace(
                                request, slotGlass, backend, out face, out reason);
                            usedBackdrop = null;
                        }
                    }
                    finally
                    {
                        // 后端同步消费完裁片才继续；快照本身由本卡外层 finally 统一释放。
                        MergeEngineDegradations(degradations);
                    }

                    var faceStarted = composeClock.Elapsed.TotalMilliseconds;
                    var cardFace = BuildCardFace(
                        card, entry, cardLight, material, face, renderedKind, input.Viewport, pointerTouched,
                        usedBackdrop, layered, slotGlass, out var cardInputs);
                    // 复用的克隆归帧库释放（Owned=true）；首次的引擎好帧入缓存（内部再克隆一份）。
                    // P0-3 结论：引擎未就绪时的「同键上一张好帧」复用已在 SettleCardFace 内先于 CPU 回退执行；
                    // 本缓存按 FA3 只承载引擎面（CPU 回退面入缓存会让回退结果冒充引擎像素）。
                    if (faceReused) cardFace = cardFace with { Owned = true };
                    else if (renderedKind == SurfaceBackendKind.Engine && face is not null && faceKey is { } storeKey)
                        _cardFaces.Store(storeKey, face);
                    buildFaceMs += composeClock.Elapsed.TotalMilliseconds - faceStarted;
                    faces[card.Key] = cardFace;
                    pixelInputs.Add(cardInputs);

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
                        else if (CommitLayered(lowerLayers, cardFace, degradations))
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
                catch (SurfaceTransientFaceMissingException)
                {
                    // 瞬态缺面保持原类型上抛：由渲染器归为 Unchanged（上一帧留屏），
                    // 不能被下面的「整卡作废」包装成确定性失败。
                    throw;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 兜底已删除：单卡失败不再留空面继续，直接以可指认原因失败。
                    throw new InvalidOperationException(
                        $"surface-card-compose-failed: card={card.Key} slot={entry.MaterialSlot}", ex);
                }
                finally
                {
                    // 快照的单一释放点：正常 / continue / 异常三条路径都不把裁片带出本卡。
                    lowerSnapshot?.Dispose();
                }
            }

            // 一次性批量产面：失败按卡归因；玻璃槽失败 ⇒ 该槽就地禁用（不整拍作废）。
            cardLoopMs = composeClock.Elapsed.TotalMilliseconds - loopStartedMs;
            if (pendingBatch is { Count: > 0 })
            {
                var batchStartedMs = composeClock.Elapsed.TotalMilliseconds;
                cardsBatched = pendingBatch.Count;
                composeStage = "batch";
                FlushBatch(
                    pendingBatch, backend, faces, degradations, input.Viewport, ct,
                    pixelInputs, composeClock, ref cardsPrimaryMs, ref cardsRendered,
                    gather.Composition, slotOverrides, assembly, ref glassSlotDisabled);
                composeStage = "card-loop";
                batchMs = composeClock.Elapsed.TotalMilliseconds - batchStartedMs;
            }

            // 分层开关的**滞回**（防逐帧开关抖动）：
            // 「关分层后引擎恢复」不能用「零回退」证明——关着分层时引擎本来就零回退，而失败可能恰恰由分层载荷
            // （裁片/只读视图）引起，于是「关→零回退→开→全回退→关」会逐帧交替，比一直关更糟（log/layer 条目闪烁）。
            // 规则：关闭后至少冷却一段时间才试探一次（初始 2s，逐次翻倍，封顶 32s，与帧率无关）；
            // 试探帧仍出现槽级失败 ⇒ 冷却翻倍，持续失败收敛为「基本常关」。
            // **注意**：本拍已按逐槽回退产面，不再作废；这里只调分层开关的节奏。
            if (glassSlotDisabled > 0 || layeredGlassHoles > 0)
            {
                // 只有「本帧确实建了累加器」才归因于分层；已关闭时再失败来自引擎本身，不重复触发/退避。
                if (layered)
                {
                    _layeredDisabledByFallback = true;
                    if (_layeredRetryInFlight)
                    {
                        _layeredCooldownMs = Math.Min(
                            _layeredCooldownMs * 2, LayeredFallbackMaxCooldownMs);
                    }

                    // 冷却按墙钟计（与帧率无关）：到期时刻 = 现在 + 当前冷却时长。
                    _layeredCooldownUntil = Environment.TickCount64 + _layeredCooldownMs;
                    _layeredRetryInFlight = false;
                    Interlocked.Increment(ref _layeredDisableTriggers);
                }
            }
            else if (_layeredDisabledByFallback)
            {
                if (Environment.TickCount64 >= _layeredCooldownUntil)
                {
                    // 冷却期满 ⇒ 下一帧试探一帧（清标志，CreateComposite 重新放行）。
                    _layeredDisabledByFallback = false;
                    _layeredRetryInFlight = true;
                    Interlocked.Increment(ref _layeredFallbackRetries);
                }
            }
            else if (_layeredRetryInFlight)
            {
                // 试探帧没有作废 ⇒ 分层载荷可用：退避归零。
                _layeredRetryInFlight = false;
                _layeredCooldownMs = LayeredFallbackCooldownMs;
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

        // 光学场：一次 CommitFrame 产出本帧唯一快照（唯一交接点）。
        // Hub 的 Fail 路径（CommitRejected / MaterialOpticsMissing / ResolutionOverflow）
        // 都是装配 Bug 或解析过载 —— 整帧废弃，走与声明组失败同一条重跑链路，
        // 禁静默回退到旧管线。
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
            }

            if (!commit.Ok)
            {
                degradations.Add(SurfaceDegradation.Create(
                    SurfaceReason.OpticalCommitFailed,
                    SurfaceDegradationStage.Compose,
                    SurfaceDegradationScope.Frame,
                    detail: "optical-commit-failed:"
                            + (commit.ErrorCode is { Length: > 0 } code ? code : commit.EmptyReason.ToString())));

                // 整帧失败（Aborted，不写板、不发布体积表；不做「改规格重跑」）：
                // Hub 的 Fail 全部来自输入校验或解析过载，都是装配 Bug，禁止静默回退。
                AbandonBeat(beatAccount, "optical-commit-failed", composeClock);
                return new ComposeAttemptResult(
                    SurfaceFrameSnapshot.Empty, true, glassSlotDisabled,
                    "optical-commit-failed:" + (commit.ErrorCode is { Length: > 0 } code2 ? code2 : commit.EmptyReason.ToString()),
                    faces, pageField, degradations);
            }
        }

        // 整窗体积并集 → 建表并发布（唯一发布点；表内 VolumeId = 全序下标）。
        // 板写入与表发布同源同拍：先写板（本帧事实），再发布表（求值侧读同一帧）。
        WriteFieldCards(fieldCards, degradations);
        if (opticalCommitted)
        {
            // 体积表改由快照派生（快照是唯一运行期光学源；声明侧并集不再进像素路径）。
            PublishVolumeTableFromSnapshot(opticalPort!.Snapshot(), volumeProtected, facts, input.Viewport, degradations);
        }
        else
        {
            PublishVolumeTable(volumeUnion, volumeProtected, facts, input.Viewport, degradations);
        }

        // 本拍「谁产的像素」的唯一事实：分母 = 真正产面的卡（继承卡不产面）。
        // 引擎面 = 分母 − CPU 回退 − 未请求引擎 − 无面；整帧实心拍的卡全部计入「未请求引擎」。
        var missingFaces = 0;
        var producedFaces = 0;
        foreach (var face in faces.Values)
        {
            if (face.Inherited) continue;
            if (face.Face is null) missingFaces++;
            else producedFaces++;
        }

        // R3 完整度（L2 §5.2）：无任何像素 ⇒ Absent（无图）；有卡缺面 ⇒ Degraded；其余 ⇒ Full。
        // 只按「本拍该产的面是否全部产出」单点判定；跳拍/阻断的「没有新像素」另由 Disposition 表达。
        var completeness = pageField is null && producedFaces == 0
            ? SurfaceFrameCompleteness.Absent
            : missingFaces > 0
                ? SurfaceFrameCompleteness.Degraded
                : SurfaceFrameCompleteness.Full;

        // CPU 主后端 = 本帧没有请求引擎：如实记入「未问」列，不从 engineFaces 里漏算。
        if (backend.Kind == SurfaceBackendKind.Cpu) shortCircuitedCards = renderableCards;
        var engineFaces = Math.Max(0, renderableCards - shortCircuitedCards - missingFaces);
        // CpuFallbackFaces 结构上恒 0（回退路径已删除）；字段保留以维持快照 schema。
        var faceSources = new SurfaceFaceSourceFacts(
            engineFaces, 0, shortCircuitedCards, missingFaces);

        var generation = Interlocked.Increment(ref _generation);
        var fingerprintStarted = composeClock.Elapsed.TotalMilliseconds;
        var fingerprint = FrameFingerprint(input, gather, pageField, pixelInputs, layered);
        fingerprintMs = composeClock.Elapsed.TotalMilliseconds - fingerprintStarted;
        var tailStartedMs = composeClock.Elapsed.TotalMilliseconds;
        // 计划段的排除集：SurfaceDegradation 是 readonly record struct，等值比较按（码, 主体, 细节），
        // 与 SurfaceDegradationSet.From 的去重口径同一个相等性；这里只是把线性扫描换成 O(1) 查找。
        var planRecordSet = new HashSet<SurfaceDegradation>(planRecords);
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
            // 页场身份（脏区判据）：页场位图每帧重建，引用不可比，版本可比。
            BackdropVersion = input.Backdrop?.Version ?? -1L,
            // R3 三面之二/之三（代次是主构造参数）：本拍刚产出的图 = 齐全度实判 + 当期（代次即最新）。
            Completeness = completeness,
            Currency = SurfaceFrameCurrency.Same,
        };

        // 唯一读面：本帧的板版本/签名/卡样本发布给三投影器（不产像素，只发布事实）。
        // 投影器读同一份 SurfaceFieldFrame；缺帧时显式回退，不各自重算。
        PublishSurfaceFieldFrame(input.WindowId, generation, fieldCards, faces);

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
        // E1：`glass` 只回答「选层规格」，本字段回答「本帧实际兑现」。同帧有卡回退 CPU 时，
        // 两者必须能并存而不自相矛盾（T2 + cpu + optics=blur 才是像素真相）。
        var glassRealized = DescribeRealizedGlass(
            frameGlassTier, frameGlassRealizedSpec ?? gather.Facts?.Glass.Spec,
            backend.Kind, renderableCards, missingFaces);
        // 单字段兑现等级：让「声明档（glass）/ 兑现视图（glassRealized）/ 兑现等级」三者同源可判，
        // 不再需要读者从 backend/blur/降级条目自行推断本帧到底有没有玻璃像素。
        var glassFidelity = FidelityOf(
            frameGlassTier, frameGlassRealizedSpec ?? gather.Facts?.Glass.Spec,
            backend.Kind, renderableCards, missingFaces);
        Volatile.Write(ref _lastGlassFidelity, glassFidelity);
        var composedSignature = (Quality: snapshot.QualityProfile,
                                 // 与打印字段**同源**：抽样键若仍按窗口档，逐卡降档的帧会被折叠掉，读者永远看不到那一行。
                                 Glass: frameGlassTier.ToString(),
                                 GlassRealized: glassRealized,
                                 GlassReason: frameGlassReason,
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
        // 形状签名 = 可见化**结构**（档 / 玻璃 / 原因 / 后端 / 环境 / 是否有降级），
        // 不含任何随卡集合或就绪状态抖动的计数（总条数、种类数）：把计数放进签名等于每帧一行。
        var composedState = string.Create(CultureInfo.InvariantCulture, $"{composedSignature.Quality}|{composedSignature.Glass}|{composedSignature.GlassRealized}|{composedSignature.GlassReason}|{composedSignature.Blur}|{composedSignature.EngineReady}|{composedSignature.Backend}|{composedSignature.Ambient}|{(composedSignature.HasDegradations ? "1" : "0")}");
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
                // 能力轴，**与 `glass` 不同源**：窗口声明是否支持模糊（不随逐卡钳制改变，B3 判据读的是「窗口本可模糊吗」）。
                // 因此 `glass=Unsupported, blur=true` 是合法且必须可读的组合：像素没走玻璃，但窗口本可模糊。
                blur = gather.Facts?.Glass.Spec.SupportsBlur ?? false,
                // 采样折叠的帧数由 generation 的跳变体现（generation 单调）；不新增字段以免破坏既有 template→行匹配。
            });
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
        // 批量通道本帧是否启用（pendingBatch 只在「无分层 + 引擎后端 + 多卡 + 开关开」时非空）。
        // 「未启用」与「已启用但 0 卡」是两件事：前者显示 n/a，后者才显示实数。
        var batchEngaged = pendingBatch is not null;
        // 「未启用」输出 n/a（字符串），「已启用」保留数值类型与格式：两者在模板里同一占位符。
        object cardsBatchedField = batchEngaged ? cardsBatched : "n/a";
        object batchMsField = batchEngaged ? Math.Round(batchMs, 2) : "n/a";
        // 类别=首发或过阈必发：慢帧阈值、首发条数、兜底窗口均在 SurfaceLogEmission.ThresholdBudgets 声明，
        // 调用点只给实测值（不再写 `generation<=3 || segmentsMs>=SlowFrameMs` 这种入参布尔）。
        if (SurfaceLogEmission.ShouldEmitBurstOrThreshold(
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
                allocKB = (GC.GetAllocatedBytesForCurrentThread() - allocAtStart) / 1024,
            });
        }

        // 前置闸状态只在开关开启时维护（默认关 ⇒ 零额外成本）；键构造失败 ⇒ 置空，下一拍照旧算。
        // 页场开启时同样维护：页场光态已剥离指针成员（页场不落指针光斑），指针移动不再使页场失效，
        // 因此「介质 + 卡片集合」等价就是真的像素等价 —— 不再需要「页场一开就一律合成」。
        if (ComposeSkipEnabled)
        {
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
        }

        return new ComposeAttemptResult(
            snapshot, false, glassSlotDisabled, string.Empty, faces, pageField, degradations);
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
        if (!ComposeSkipEnabled) return false;

        // 上一拍有玻璃槽被逐槽禁用：输入虽然没变，「能否兑现玻璃」可能已经变了
        //（引擎恢复/分层冷却到期），跳过会把禁用形态永久留在屏上。
        if (_lastGlassSlotDisabled) return false;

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
            // 否则 `_layeredDisabledByFallback` 单独翻转（其余字段不变）时键仍相等 ⇒ 跳过合成、
            // 复用带 FrameLayered=true 的旧指纹，而本帧实际应为 false。
            var layeredCandidate = !_layeredDisabledByFallback;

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
                var material = MaterialOf(gather, entry);
                cards.Text(FaceFingerprint(
                    card, entry, cardLight, material,
                    pointerTouched: false,
                    FaceBoundsDipOf(card, material, input.Viewport), input.Backdrop, false,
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
    /// 本帧逐槽声明计划（**一帧一份**）：每个槽按自己的声明取规格；不存在帧级 All/None。
    /// <para>全玻璃 / 混合 / 全实心都是这份表的自然结果；<see cref="FrameSpec"/> 只用于诊断与无槽上下文。</para>
    /// </summary>
    private sealed class FrameGlassPlan
    {
        private readonly IReadOnlyDictionary<string, SurfaceGlassSpec> _specs;

        public FrameGlassPlan(
            UiFrameSpecPlan slots,
            IReadOnlyDictionary<string, SurfaceGlassSpec> specs,
            SurfaceGlassSpec frameSpec,
            SurfaceGlassSpec? layeredSpec,
            ISurfaceRenderBackend backend,
            string reason)
        {
            Slots = slots;
            _specs = specs;
            FrameSpec = frameSpec;
            LayeredSpec = layeredSpec;
            Backend = backend;
            Reason = reason;
        }

        /// <summary>逐槽声明结论（唯一解析产物的原样保留）。</summary>
        public UiFrameSpecPlan Slots { get; }

        /// <summary>诊断/无槽上下文用的代表规格（逐槽中最严的一档）。</summary>
        public SurfaceGlassSpec FrameSpec { get; }

        /// <summary>有声明组时需要建累加器的窗口规格；无声明组 ⇒ null（不建分层）。</summary>
        public SurfaceGlassSpec? LayeredSpec { get; }

        /// <summary>本帧像素后端（帧入口定稿）。</summary>
        public ISurfaceRenderBackend Backend { get; }

        /// <summary>帧级原因（单一规格的原因，或 <c>mixed:g=…,f=…</c>）。</summary>
        public string Reason { get; }

        /// <summary>按槽取本帧规格（未登记 ⇒ 帧代表规格，不另造第二份）。</summary>
        /// <param name="slot">材质槽。</param>
        public SurfaceGlassSpec SpecFor(string slot)
            => _specs.TryGetValue(slot, out var spec) ? spec : FrameSpec;
    }

    /// <summary>
    /// 一次合成尝试的结果。
    /// <para><see cref="GlassSlotDisabled"/> = 本拍被逐槽禁用的玻璃卡数（该槽就地降为
    /// <see cref="SurfaceGlassSpec.WithoutBackdrop"/> 形态并记账；**不**作废已产出的像素）。</para>
    /// <para><see cref="Aborted"/> = 非玻璃的帧级失败（如光学提交装配 Bug）；该结果不是成品，
    /// 由外层显式失败，不再「改规格重跑」。</para>
    /// </summary>
    private readonly record struct ComposeAttemptResult(
        SurfaceFrameSnapshot Snapshot,
        bool Aborted,
        int GlassSlotDisabled,
        string Reason,
        IReadOnlyDictionary<string, SurfaceCardFace> Faces,
        Bitmap? PageField,
        List<SurfaceDegradation> Degradations)
    {
        /// <summary>丢弃未成品的自有像素（CPU 面 + 页场）。引擎面是借用的，不释放。</summary>
        public void DisposeUncommitted()
        {
            foreach (var face in Faces.Values) face.Release();
            PageField?.Dispose();
        }
    }

    /// <summary>
    /// 逐槽规格解析（**生产调用点 = 1**）：产面槽集合 × 表行 × 帧事实 → 每槽规格。
    /// <para>本方法不做「玻璃/实心」帧判定：<see cref="TransparencyGate.ResolveFrameSpecs"/> 只回答
    /// 「该槽要不要背板」，<see cref="SurfaceSlotSpecResolver"/> 只把不要背板的槽映射到其材质声明形态。</para>
    /// <para>逐卡失败后的「该槽禁用玻璃」不在这里预判：规格表只表达**声明**，
    /// 运行期禁用由卡循环的槽级覆盖（<see cref="SurfaceGlassSpec.WithoutBackdrop"/>）承载。</para>
    /// </summary>
    private FrameGlassPlan PlanFrameSpecs(
        SurfaceGatherFrame gather, IReadOnlyList<SurfaceCardGeometry> ordered,
        ISurfaceRenderBackend picked)
    {
        var slots = PaintedSlotsOf(gather, ordered);
        var compute = picked.Kind == SurfaceBackendKind.Engine
            ? UiGlassCompute.Engine
            : UiGlassCompute.Cpu;
        // 本帧事实缺失不再默认成 Opaque：那会把「没采集到事实」伪装成「声明为不透明」。
        if (gather.Facts is not { } frameFacts)
        {
            throw new InvalidOperationException(
                "surface-frame-facts-missing: 逐槽规格必须有本帧事实（禁以 SurfaceGlassSpec.Opaque 兜底）");
        }

        var window = frameFacts.Glass.Spec;
        var declarations = TransparencyGate.ResolveFrameSpecs(
            slots, gather.Plan.Transparency.Rows, new UiFrameTransparencyFacts(compute), window.EmitsBackdrop);

        var specs = new Dictionary<string, SurfaceGlassSpec>(slots.Count, StringComparer.Ordinal);
        SurfaceGlassSpec? frameSpec = null;
        var backdropSlots = 0;
        var fallbackSlots = 0;
        // 显式降级清单（P0-3）：槽名必须随原因链落盘，只给 `f=N` 无法定位是哪些槽被降成回退形态。
        var fallbackSlotNames = new List<string>();
        foreach (var slot in slots)
        {
            var decl = declarations.SpecFor(slot);
            var spec = SurfaceSlotSpecResolver.Resolve(window, decl, MaterialOfSlot(gather, ordered, slot));
            specs[slot] = spec;
            if (spec.EmitsBackdrop) backdropSlots++;
            else
            {
                fallbackSlots++;
                fallbackSlotNames.Add(slot);
            }

            if (frameSpec is null || spec.Tier < frameSpec.Tier) frameSpec = spec;
        }

        var realized = frameSpec ?? window;
        // 只有「声明组非空」才建累加器。
        var layeredSpec = backdropSlots > 0 ? window : null;
        var reason = backdropSlots == 0
            ? (string.IsNullOrEmpty(realized.Reason)
                ? TransparencyGate.ReasonFrameGlassUnsupported
                : realized.Reason)
            : fallbackSlots == 0
                ? realized.Reason
                : "mixed:g=" + backdropSlots.ToString(CultureInfo.InvariantCulture)
                  + ",f=" + fallbackSlots.ToString(CultureInfo.InvariantCulture);
        if (fallbackSlotNames.Count > 0)
        {
            reason = reason + "|slots=" + string.Join(",", fallbackSlotNames);
        }

        return new FrameGlassPlan(declarations, specs, realized, layeredSpec, picked, reason);
    }

    /// <summary>某个产面槽的已解析材质（取该槽第一张产面卡；找不到 ⇒ null）。</summary>
    private static ResolvedMaterial? MaterialOfSlot(
        SurfaceGatherFrame gather, IReadOnlyList<SurfaceCardGeometry> ordered, string slot)
    {
        foreach (var card in ordered)
        {
            var entry = gather.Decor.For(card.Key) ?? SurfaceDecorEntry.Missing(card.Key, card.MaterialSlot);
            if (entry.Inherits) continue;
            if (!string.Equals(entry.MaterialSlot, slot, StringComparison.Ordinal)) continue;
            return MaterialOf(gather, entry);
        }

        return null;
    }

    /// <summary>本帧产面槽（去重，保持层序）：不产面角色（host/nested/leaf/stream）不参与玻璃判定。</summary>
    private static List<string> PaintedSlotsOf(
        SurfaceGatherFrame gather, IReadOnlyList<SurfaceCardGeometry> ordered)
    {
        var slots = new List<string>(ordered.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in ordered)
        {
            var entry = gather.Decor.For(card.Key) ?? SurfaceDecorEntry.Missing(card.Key, card.MaterialSlot);
            if (entry.Inherits) continue;
            if (!seen.Add(entry.MaterialSlot)) continue;
            slots.Add(entry.MaterialSlot);
        }

        return slots;
    }

    /// <summary>批量通道的挂起卡（渲染上下文；仅无分层帧使用，裁片恒为 null）。</summary>
    private readonly record struct PendingCard(
        SurfaceCardGeometry Card,
        SurfaceDecorEntry Entry,
        SurfaceLightState? CardLight,
        ResolvedMaterial? Material,
        SurfaceBackendRequest Request,
        bool PointerTouched);

    /// <summary>产单卡面（单卡与批量共用同一构造，避免指纹/所有权口径漂移）。</summary>
    /// <param name="backdrop">本卡**实际**采样的 backdrop（分层裁片或窗口背景；不是期望值/上一次的值）。</param>
    /// <param name="layered">本帧是否真的分层（累加器建成）。</param>
    /// <param name="inputs">本卡的像素输入（整帧指纹的逐卡来源，与面指纹同一实例）。</param>
    private static SurfaceCardFace BuildCardFace(
        SurfaceCardGeometry card, SurfaceDecorEntry entry, SurfaceLightState? cardLight,
        ResolvedMaterial? material, Bitmap? face, SurfaceBackendKind renderedKind,
        SurfaceViewport viewport, bool pointerTouched, SurfaceTextureFrame? backdrop, bool layered,
        SurfaceGlassSpec? glass, out SurfacePixelInputs inputs)
    {
        var faceBoundsDip = FaceBoundsDipOf(card, material, viewport);
        inputs = FaceFingerprint(
            card, entry, cardLight, material, pointerTouched, faceBoundsDip, backdrop, layered,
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
            // 玻璃事实的唯一写入点：该槽规格 `EmitsBackdrop`（档位 ∧ 兑现，全库同一判据）⇒ 参与玻璃重合成。
            Glass = glass is { EmitsBackdrop: true },
        };
    }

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
        var face = FaceBoundsDipOf(card, material, viewport);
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
            var material = MaterialOf(gather, entry);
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

    /// <summary>面矩形（DIP）：卡矩形外扩材质 pad（与 <see cref="SurfaceFaceGeometry.ComputePadPx"/> 同一正算）。</summary>
    private static RectangleF FaceBoundsDipOf(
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
    /// 批量产面：一次跨边界调用 + 逐卡归因。
    /// <para>前置条件：调用方已确认本帧无分层累加器（卡间无像素依赖），因此不需要裁片、叠入与层日志。</para>
    /// <para>批量通道**自身**逐卡检查取消：跨边界调用不可拆分，但批内每卡的归因/建面都可取消。</para>
    /// <para>耗时与单卡分支同口径累加进本帧的 <c>cardsPrimaryMs</c> / <c>cardsRendered</c>（同一 <c>composeClock</c>）。</para>
    /// </summary>
    private void FlushBatch(
        List<PendingCard> pending, ISurfaceRenderBackend backend,
        Dictionary<string, SurfaceCardFace> faces, List<SurfaceDegradation> degradations,
        SurfaceViewport viewport, CancellationToken ct,
        List<SurfacePixelInputs> pixelInputs, Stopwatch composeClock,
        ref double cardsPrimaryMs, ref int cardsRendered,
        SurfaceCompositionCapability composition,
        Dictionary<string, SurfaceGlassSpec> slotOverrides,
        SurfaceFrameAssembly assembly,
        ref int glassSlotDisabled)
    {
        var count = pending.Count;
        // 帧级单后端（B3）：批量通道不按「上一批未就绪」缩减提交面，整批一次提交；
        // 玻璃槽没有面 ⇒ 该槽就地禁用（不整拍作废），非玻璃槽仍按原通道产面。
        var submitCount = count;

        var requests = new SurfaceBackendRequest[submitCount];
        for (var i = 0; i < submitCount; i++) requests[i] = pending[i].Request;

        var bitmaps = new Bitmap?[submitCount];
        var reasons = new string[submitCount];
        var engineStarted = composeClock.Elapsed.TotalMilliseconds;
        try
        {
            backend.TryRenderMany(requests, bitmaps, reasons);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 批量入口本身失败 ⇒ 全批按未产出处理，逐卡继续走 CPU 回退，不杀整帧。
            for (var i = 0; i < submitCount; i++) reasons[i] = ex.GetType().Name;
        }
        finally
        {
            // 引擎侧耗时：整批一次跨边界调用的墙钟（含批内逐卡读回），口径与单卡分支的 TryRender 段一致。
            cardsPrimaryMs += composeClock.Elapsed.TotalMilliseconds - engineStarted;
            // 与单卡分支同口径：cardsRendered = 真正请求过主后端的卡数（探针批只有 1）。
            cardsRendered += submitCount;
        }

        MergeEngineDegradations(degradations);

        for (var i = 0; i < count; i++)
        {
            Interlocked.Increment(ref _batchCancelChecks);
            ct.ThrowIfCancellationRequested();

            var item = pending[i];
            // 本卡规格来自自己的槽（请求事实里已带）+ 本拍运行期覆盖（同槽禁用后沿用回退形态）。
            var declared = item.Request.Facts?.Glass.Spec;
            var glass = declared is null
                ? null
                : SlotSpecOf(item.Entry.MaterialSlot, declared, slotOverrides);
            var usesBackdrop = glass?.EmitsBackdrop ?? false;
            var glassToken = SurfacePixelInputs.GlassTokenOf(glass);

            try
            {
                var face = bitmaps[i];
                var reason = reasons[i] ?? string.Empty;
                var rendered = face is not null;
                var renderedKind = backend.Kind;
                // R1：批量通道只在「无分层累加器」时启用 ⇒ 面不含前序卡裁片，可复用。
                var faceKey = (SurfaceCardFaceCache.Key?)CardFaceKeyOf(
                    item.Card.Key, item.Card, item.Material, item.CardLight, item.PointerTouched,
                    viewport, composition, item.Request.Backdrop, glassToken);
                // 归因骨架单源（与单卡共用）：瞬态计数、CPU 回退、光学缺项、空面记账都在 SettleCardFace 里。
                var settled = SettleCardFace(
                    item.Request, face, rendered, reason, renderedKind,
                    degradations, glass, item.Card.Key, item.Entry.MaterialSlot,
                    composition, reuseKey: faceKey);
                face = settled.Face;
                rendered = settled.Rendered;
                renderedKind = settled.Kind;
                var usedBackdrop = settled.UsedBackdrop;
                var reused = settled.Reused;

                if (usesBackdrop && glass is not null && !settled.Rendered)
                {
                    // 该槽就地禁用玻璃：用回退形态重产这一张卡，失败也不否决整帧。
                    glass = DisableGlassSlot(
                        item.Entry.MaterialSlot, glass, item.Material, item.Card.Key,
                        string.IsNullOrEmpty(reason) ? "engine-no-face" : reason,
                        slotOverrides, degradations);
                    glassSlotDisabled++;
                    faceKey = null;
                    reused = false;
                    rendered = TryRenderFallbackFace(
                        item.Request, glass, backend, out face, out reason);
                    usedBackdrop = null;
                }

                var batchFace = BuildCardFace(
                    item.Card, item.Entry, item.CardLight, item.Material, face, renderedKind, viewport,
                    item.PointerTouched, usedBackdrop, false,
                    glass ?? declared, out var cardInputs);
                // 复用的克隆归帧库释放（Owned=true）；首次的引擎好帧入缓存（与 FA3 同口径）。
                if (reused) batchFace = batchFace with { Owned = true };
                else if (settled.Kind == SurfaceBackendKind.Engine && face is not null && faceKey is { } storeKey)
                    _cardFaces.Store(storeKey, face);
                faces[item.Card.Key] = batchFace;
                pixelInputs.Add(cardInputs);
            }
            catch (SurfaceTransientFaceMissingException)
            {
                // 同单卡：瞬态缺面保持原类型，交给渲染器按「本拍不出帧」处置。
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 兜底已删除：批量通道单卡失败同样直接失败（禁留空面继续）。
                throw new InvalidOperationException(
                    $"surface-card-compose-failed: card={item.Card.Key} slot={item.Entry.MaterialSlot}", ex);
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

    /// <summary>一次「主后端结果 → CPU 回退 → 归因记账」的结算（单卡与批量共用同一形态）。</summary>
    /// <param name="Face">最终可用的卡面（失败 ⇒ null）。</param>
    /// <param name="Rendered">最终是否有像素。</param>
    /// <param name="Kind">最终出像素的后端。</param>
    /// <param name="UsedBackdrop">最终实际参与绘制的背景（回退可能换成窗口级）。</param>
    private readonly record struct CardSettlement(
        Bitmap? Face, bool Rendered, SurfaceBackendKind Kind, SurfaceTextureFrame? UsedBackdrop, bool Reused);

    /// <summary>
    /// 单卡与批量共用的**唯一归因骨架**：瞬态计数 → 同键好帧复用 → 光学缺项 → 空面记账。
    /// <para>兜底（逐卡改打 CPU）已删除：失败只如实返回/抛出，由外层按声明组处置（否则就是半玻璃半实心）。</para>
    /// </summary>
    /// <param name="request">主后端请求。</param>
    /// <param name="face">主后端产出的卡面（失败 ⇒ null）。</param>
    /// <param name="rendered">主后端是否成功。</param>
    /// <param name="reason">主后端原因码。</param>
    /// <param name="kind">主后端类型。</param>
    /// <param name="degradations">本帧降级账。</param>
    /// <param name="glassSpec">本卡玻璃规格（光学缺项判据）。</param>
    /// <param name="cardKey">卡主体键。</param>
    /// <param name="slot">本卡材质槽（P0-3：降级条目必须能按槽定位，不能只给卡键与总数）。</param>
    /// <param name="composition">宿主合成能力（影子记录用）。</param>
    /// <param name="reuseKey">同键好帧复用键（null ⇒ 不复用）。</param>
    private CardSettlement SettleCardFace(
        SurfaceBackendRequest request, Bitmap? face, bool rendered, string reason,
        SurfaceBackendKind kind,
        List<SurfaceDegradation> degradations, SurfaceGlassSpec? glassSpec, string cardKey, string slot,
        SurfaceCompositionCapability composition, SurfaceCardFaceCache.Key? reuseKey)
    {
        // 「请求过引擎」是瞬态尝试计数的前提：CPU 后端根本没问引擎，它的原因码不是引擎返回值。
        // 按段解析（不是整串等值）：桥的复合码是 `分类码|明细`，warming 在明细段里。
        var transient = kind != SurfaceBackendKind.Cpu && (!rendered || face is null)
                        && SurfaceFrameReasonLine.IsTransient(reason);
        if (transient) Interlocked.Increment(ref _engineReadbackNotReadyBeats);

        var usedBackdrop = request.Backdrop;
        // 兜底已删除：引擎没给面时只允许复用同键好帧（幂等重试），不再改打 CPU 替身。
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
            // 瞬态缺面（引擎回读未就绪 / 槽节流）：本卡这一拍没有新像素，但**不否决整帧**。
            // 策略（唯一）：先复用同键好帧（见上，命中即返回）；到这里说明没有可复用的面 ⇒
            // 该卡按「缺面」入降级账，由上层按既有「留空面/分层缺口」路径继续合成。
            // 判据层级：单卡产面是 micro，"整帧能否交付" 是 macro；micro 不得越级否决 macro。
            if (SurfaceFrameReasonLine.IsTransient(reason))
            {
                degradations.Add(SurfaceDegradation.Create(
                    SurfaceReason.CardFaceMissing, SurfaceDegradationStage.Compose,
                    SurfaceDegradationScope.Card, subject: cardKey));
                return new CardSettlement(null, false, kind, usedBackdrop, false);
            }

            // 非瞬态缺面同样不否决整帧：该卡按「缺面」入降级账并继续（与瞬态同一出口）。
            // 保留槽/卡/原因三项定位；必需槽（如玻璃背板组）的失败由调用方 slotUsesBackdrop 分支单独裁决。
            degradations.Add(SurfaceDegradation.Create(
                SurfaceReason.CardFaceMissing, SurfaceDegradationStage.Compose,
                SurfaceDegradationScope.Card, subject: cardKey,
                detail: $"slot={slot} backend={kind} reason={reason}"));
            return new CardSettlement(null, false, kind, usedBackdrop, false);
        }

        // F0/F2 影子：逐卡冻结现状结论 + 真实帧计划（成功/失败同记；关闭开关时零行为变化）。
        SurfaceFramePlanShadow.Record(request, composition, rendered, kind, reason);

        return new CardSettlement(face, rendered, kind, usedBackdrop, false);
    }

    /// <summary>
    /// CPU 算路缺项入**既有**帧级降级账：只在本卡真的由 CPU 出像素、且该算路缺项时记一条（detail = 含算路的完整名）。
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
    /// 本帧**兑现视图**（E1）：`T2/cpu/optics=blur` 一类机器可读名。
    /// <para>档位取本帧最严卡的选层档；算路取「实际出像素的卡」；光学项取该算路的交付表
    /// （混合帧取 CPU 与 Engine 的共同兑现项，缺表 ⇒ <c>unknown</c>，不冒充全兑现）。</para>
    /// <para>分母 = 真正产面的卡（renderable − missing）：无面卡既不产引擎像素也不产 CPU 像素，
    /// 把它们算进分母会把「有卡无像素」抬成 engine 兑现（ERR-03）。</para>
    /// </summary>
    private static string DescribeRealizedGlass(
        GlassTier tier, SurfaceGlassSpec? spec, SurfaceBackendKind backendKind,
        int renderableCards, int missingFaces)
    {
        var compute = SurfaceGlassDeliveryView.ComputeNone;
        var pixelCards = Math.Max(0, renderableCards - missingFaces);
        if (pixelCards > 0)
        {
            // CPU 回退路径已删除：非 CPU 主后端时不存在同帧混源，ComputeMixed 不可达。
            compute = backendKind == SurfaceBackendKind.Cpu
                ? SurfaceGlassDeliveryView.ComputeCpu
                : SurfaceGlassDeliveryView.ComputeEngine;
        }

        var delivered = DeliveredFeaturesOf(spec, compute);
        var optics = delivered is null
            ? SurfaceGlassDeliveryView.OpticsUnknown
            : SurfaceGlassDeliveryView.OpticsTextOf(delivered);
        return SurfaceGlassDeliveryView.FormatName(tier, compute, optics);
    }

    /// <summary>
    /// 本帧玻璃兑现等级（**单一词**，供日志/健康面/断言共用）：
    /// <c>exact</c> = 声明光学全兑现；<c>emulated</c> = 只能近似（含 CPU 回退/部分光学缺项）；
    /// <c>opaque</c> = 没有玻璃像素；<c>none</c> = 本帧没有可产面卡；<c>unknown</c> = 缺交付表。
    /// </summary>
    private static string FidelityOf(
        GlassTier tier, SurfaceGlassSpec? spec, SurfaceBackendKind backendKind,
        int renderableCards, int missingFaces)
    {
        var pixelCards = Math.Max(0, renderableCards - missingFaces);
        if (pixelCards <= 0) return SurfaceGlassFidelityText.None;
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
    /// 登记「本拍合成被中止」到这一拍的账上（**放弃唯一写点**：只有合成的取消出口调用）；
    /// 原因码取自状态词表、明细只放结构化键值，开销量 = 被中止时已经付出的合成墙钟。
    /// <para>读侧（相位账）从同一笔账投影，因此 <c>abandoned</c> 行与 <c>phases</c> 行不再各说一套：
    /// 此前放弃拍不入账，三个出口分别写成 <c>composeMs=absent / outcome=skipped / abort=not-accounted</c>。</para>
    /// </summary>
    private static void AbandonBeat(FrameBeatAccount account, string stage, Stopwatch clock)
    {
        var costMs = clock.Elapsed.TotalMilliseconds;
        account.Abandon(new FrameBeatAbandon(
            SurfaceFrameStatusVocabulary.Canceled,
            FormattableString.Invariant($"stage={stage};costMs={costMs:0.###}"),
            costMs));
    }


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
        // 无声明组（没有任何槽声明要背板）⇒ 不建累加器；这不是降级，无需记账。
        if (spec is null) return null;

        var demand = SurfaceBackdropDemandRules.Of(spec, backendKind);

        // 供给判定先行：即使本帧 NotRequired 也照读（判据不短路），两轴各自留痕（同一 Describe() 对账）。
        // 记账口径：进行中/不可用**无条件**记（它们正是会被自身后果遮蔽的根因）；
        // 「未请求」只在**本帧需要背板**时记（不需要 + 未请求 = 非玻璃窗口的常态，属静态属性、不是逐帧事件）。
        var provision = SurfaceBackdropProvision.Evaluate(input.Backdrop, demand);
        if (provision.Withheld && (provision.Needed || provision.State != SurfaceSourceState.NotRequested))
        {
            // 四态各有其码，**互不合并**：把「进行中 / 未请求」并进「不可用」，就是把「还没采到」「没人要」
            // 记成「没有能力」—— 这正是根因被自身后果遮蔽的机制。
            // 等待两态用状态码（BackdropPending / BackdropNotRequested），层次由 Stage/Scope 表达，
            // 不再另立「Layered*」同义码（同一状态两个名字 = 读者拿不到额外信息）。
            var degraded = provision.State == SurfaceSourceState.Unavailable
                           && spec.OpticsDegrades.Count > 0;
            var code = provision.State switch
            {
                SurfaceSourceState.InProgress => SurfaceReason.BackdropPending,
                SurfaceSourceState.NotRequested => SurfaceReason.BackdropNotRequested,
                _ => degraded ? SurfaceReason.LayeredBackdropDegraded : SurfaceReason.LayeredBackdropAbsent,
            };
            degradations.Add(SurfaceDegradation.Create(
                code, SurfaceDegradationStage.Layer, SurfaceDegradationScope.Window,
                detail: provision.Describe()));
        }

        // 上一拍有玻璃槽失败（槽级禁用 / 玻璃槽缺面）⇒ 本帧起关闭分层；引擎恢复（整帧成功）后由合成循环末解除。
        if (_layeredDisabledByFallback) return null;

        // 分层总开关 = 累加器闸门（不是需求）：关闭时本帧仍可能需要背板像素（窗口级背景的玻璃）。
        if (!SurfaceLayerComposite.Enabled) return null;

        if (!provision.Admits || input.Backdrop is not { } backdrop) return null;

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
        FrameGlassPlan plan, string slot, Dictionary<string, SurfaceGlassSpec> overrides)
        => overrides.TryGetValue(slot, out var spec) ? spec : plan.SpecFor(slot);

    /// <summary>逐槽规格（批量通道：请求事实里已带声明规格）。</summary>
    private static SurfaceGlassSpec SlotSpecOf(
        string slot, SurfaceGlassSpec declared, Dictionary<string, SurfaceGlassSpec> overrides)
        => overrides.TryGetValue(slot, out var spec) ? spec : declared;

    /// <summary>
    /// 逐槽禁用玻璃：本拍该槽降为 <see cref="SurfaceGlassSpec.WithoutBackdrop"/> 形态并记一条卡级降级，
    /// 同槽后续卡直接沿用。**效果级局部失败**：不回溯已产出的面、不触发整帧重跑。
    /// </summary>
    private static SurfaceGlassSpec DisableGlassSlot(
        string slot, SurfaceGlassSpec current, ResolvedMaterial? material, string cardKey, string cause,
        Dictionary<string, SurfaceGlassSpec> overrides, List<SurfaceDegradation> degradations)
    {
        if (material is null)
        {
            throw new InvalidOperationException($"surface-slot-material-missing: slot={slot}");
        }

        // 回退键只取材质声明的 fallback（与 SurfaceSlotSpecResolver 同一口径）。
        var fallbackKey = string.IsNullOrWhiteSpace(material.Fallback) ? material.FallbackUsed : material.Fallback;
        if (string.IsNullOrWhiteSpace(fallbackKey))
        {
            throw new InvalidOperationException(
                $"surface-slot-fallback-missing: slot={slot} material={material.MaterialId}");
        }

        var fallback = current.WithoutBackdrop(fallbackKey, "glass-slot-disabled:" + cause);
        overrides[slot] = fallback;
        degradations.Add(SurfaceDegradation.Create(
            SurfaceReason.GlassUnsupported, SurfaceDegradationStage.Compose,
            SurfaceDegradationScope.Card, subject: cardKey,
            detail: "glass-slot-disabled:slot=" + slot + ":" + cause));
        return fallback;
    }

    /// <summary>
    /// 用回退规格为单卡重产像素（**只允许同一后端**）：仍产不出面 ⇒ 该卡留缺口。
    /// <para>为什么不再改打 CPU：逐卡换后端会让「整帧单后端 / <c>CpuFallbackFaces==0</c> / B3
    /// <c>BackendSwitches==0</c>」三条既有判据同时失真（E1）。单后端不变式优先，失败诚实留空。</para>
    /// </summary>
    private static bool TryRenderFallbackFace(
        SurfaceBackendRequest request, SurfaceGlassSpec fallback,
        ISurfaceRenderBackend frameBackend,
        out Bitmap? face, out string reason)
    {
        var fallbackRequest = request with
        {
            Facts = request.Facts is { } facts
                ? facts with { Glass = facts.Glass with { Spec = fallback } }
                : null,
            // 回退形态不采背板：请求里不留裁片引用，避免后端按旧规格取样。
            Backdrop = null,
        };

        return frameBackend.TryRender(fallbackRequest, out face, out reason) && face is not null;
    }

    /// <summary>
    /// 选后端（**唯一决策点**）。
    /// <para>无光态 ⇒ 引擎只能逐卡报 <c>light-unavailable</c> 再逐卡回落 CPU：入口直接走 CPU，省掉每卡一次跨边界往返
    /// （「13/15 张卡全走 CPU 卡面」那条老问题的正解位置）。该分支**不新增降级条目**，保持 kinds/subjects 口径不变。</para>
    /// </summary>
    private ISurfaceRenderBackend Pick(
        SurfaceCompositionCapability composition, SurfaceFrameBudget budget, SurfaceLightState? light)
    {
        if (light is null)
        {
            Interlocked.Increment(ref _lightNullCpuPicks);
            return _backends[SurfaceBackendKind.Cpu];
        }

        var wantsEngine = composition.Mode == SurfaceCompositionMode.EngineComposition;
        if (!wantsEngine) return _backends[SurfaceBackendKind.Cpu];

        var engineEnabled = _presentation?.Current.EngineEnabled ?? SurfaceEngineFramePump.Enabled;
        if (engineEnabled
            && budget.Quality != SurfaceFrameQuality.Minimal
            && _backends.TryGetValue(SurfaceBackendKind.Engine, out var engine)
            && engine.Status.IsReady)
        {
            return engine;
        }

        // 兜底已删除：声明要求引擎合成时不再悄悄改打 CPU（那会把「引擎没就绪」伪装成「CPU 正常出图」）。
        // 引擎没就绪是确定性故障，直接抛出由失败账归因，不再产「BackendMissing」降级（该码恒假分支已删）。
        throw new InvalidOperationException(
            "surface-engine-not-ready: composition=engine ∧ engine 不可达（禁以 CPU 替身兜底）");
    }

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

    /// <summary>
    /// 单卡像素输入（**指纹唯一派生点**）：面指纹与整帧指纹的逐卡段都取 <see cref="SurfacePixelInputs.Card"/>。
    /// <para>返回的是像素输入实例而不是哈希串：同一实例既用于 <see cref="SurfaceCardFace.Fingerprint"/>（取 <c>Token()</c>），
    /// 也进整帧指纹，避免两处各自拼字段。禁止在此拼字段——字段列表单源在 <see cref="SurfacePixelInputs"/>。</para>
    /// </summary>
    private static SurfacePixelInputs FaceFingerprint(
        SurfaceCardGeometry card, SurfaceDecorEntry entry, SurfaceLightState? light, ResolvedMaterial? material,
        bool pointerTouched, RectangleF faceBoundsDip, SurfaceTextureFrame? backdrop, bool layered,
        SurfaceGlassSpec? glass = null, string renderedKind = "unknown")
        => SurfacePixelInputs.Card(
            card, entry, faceBoundsDip, light, material, pointerTouched, backdrop, layered, glass, renderedKind);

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

/// <summary>
/// 瞬态缺面（引擎回读未就绪 / 槽节流 / 回读积压）：**本拍没有画出这张面**，不是渲染失败。
/// <para>为什么单列类型：读侧必须把「这一拍没画完」与「确定性故障」分开处置——
/// 前者归 Unchanged（上一帧继续留在屏上），后者才记帧刷新失败。
/// 判据来源唯一 = <see cref="SurfaceFrameReasonLine.IsTransient"/>（按段解析）。</para>
/// </summary>
public sealed class SurfaceTransientFaceMissingException : InvalidOperationException
{
    public SurfaceTransientFaceMissingException(string cardKey, string slot, string reason)
        : base($"surface-card-face-missing: card={cardKey} slot={slot} reason={reason}")
    {
        CardKey = cardKey;
        Slot = slot;
        Reason = reason;
    }

    /// <summary>卡主体键（定位用）。</summary>
    public string CardKey { get; }

    /// <summary>材质槽（定位用）。</summary>
    public string Slot { get; }

    /// <summary>引擎返回的瞬态原因串（按段可解析）。</summary>
    public string Reason { get; }
}
