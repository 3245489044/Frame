#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Card.Contract.Plan;
using Share.Conversation.Rendering.Surface;
using Share.Conversation.Rendering.Surface.Contract;
using Share.SurfacePaint.Engine;
using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 本帧后端选择（**唯一决策点**）。语义与旧 <c>SurfaceFrameComposer.Pick</c> 一致，不在此新增分支。
/// <para>无光帧只有「确实要画玻璃」才保留引擎：玻璃采样背板不依赖光，改打 CPU 会让该槽只能产实心回退面。</para>
/// <para>声明要求引擎合成但引擎不可达 ⇒ 显式失败；兜底改打 CPU 会把「引擎没就绪」伪装成「CPU 正常出图」。</para>
/// </summary>
internal static class SurfaceBackendSelector
{
    private static long _lightNullCpuPicks;

    /// <summary>无光且不需要背板 ⇒ 直落 CPU 的次数（进程级累计，跨窗口共享）。</summary>
    public static long LightNullCpuPicks => System.Threading.Interlocked.Read(ref _lightNullCpuPicks);

    /// <summary>选择本帧后端（唯一实现）。</summary>
    /// <param name="backends">已装配后端（Cpu 必存在）。</param>
    /// <param name="presentation">窗口级呈现设置源（null ⇒ 回落静态开关）。</param>
    /// <param name="composition">宿主合成能力。</param>
    /// <param name="budget">帧预算。</param>
    /// <param name="light">窗口级光态（null ⇒ 无光）。</param>
    /// <param name="glassNeedsBackdrop">本帧是否有槽声明要背板。</param>
    /// <exception cref="InvalidOperationException">声明引擎合成但引擎未装配/未就绪。</exception>
    public static ISurfaceRenderBackend Select(
        IReadOnlyDictionary<SurfaceBackendKind, ISurfaceRenderBackend> backends,
        ISurfacePresentationSource? presentation,
        SurfaceCompositionCapability composition,
        SurfaceFrameBudget budget,
        SurfaceLightState? light,
        bool glassNeedsBackdrop)
    {
        ArgumentNullException.ThrowIfNull(backends);

        if (light is null && !glassNeedsBackdrop)
        {
            System.Threading.Interlocked.Increment(ref _lightNullCpuPicks);
            return backends[SurfaceBackendKind.Cpu];
        }

        var wantsEngine = composition.Mode == SurfaceCompositionMode.EngineComposition;
        if (!wantsEngine) return backends[SurfaceBackendKind.Cpu];

        var engineEnabled = presentation?.Current.EngineEnabled ?? SurfaceEngineFramePump.Enabled;
        if (engineEnabled
            && budget.Quality != SurfaceFrameQuality.Minimal
            && backends.TryGetValue(SurfaceBackendKind.Engine, out var engine)
            && engine.Status.IsReady)
        {
            return engine;
        }

        throw new InvalidOperationException(
            "surface-engine-not-ready: composition=engine ∧ engine 不可达（禁以 CPU 替身兜底）");
    }
}

/// <summary>
/// 本帧逐槽声明计划（**一帧一份**）：每个槽按自己的声明取规格；不存在帧级 All/None。
/// <para>全玻璃 / 混合 / 全实心都是这份表的自然结果；<see cref="FrameSpec"/> 只用于诊断与无槽上下文。</para>
/// <para>类型从 Composer 私有嵌套提升为一等结构：后端、逐槽规格、分层规格、原因四项由同一构建点产出，
/// 后续 <see cref="SurfaceLayerAdmissionRules"/> 与逐卡交付都只读这份结论，不再各自重判。</para>
/// </summary>
internal sealed class SurfaceFrameCompositionPlan
{
    private readonly IReadOnlyDictionary<string, SurfaceGlassSpec> _specs;

    public SurfaceFrameCompositionPlan(
        UiFrameSpecPlan slots,
        IReadOnlyDictionary<string, SurfaceGlassSpec> specs,
        SurfaceGlassSpec frameSpec,
        SurfaceGlassSpec? layeredSpec,
        ISurfaceRenderBackend backend,
        string reason,
        SurfaceGlassSpec windowSpec,
        SurfaceGlassBackdropFacts windowBackdrop)
    {
        Slots = slots;
        _specs = specs;
        FrameSpec = frameSpec;
        LayeredSpec = layeredSpec;
        Backend = backend;
        Reason = reason;
        WindowSpec = windowSpec;
        WindowBackdrop = windowBackdrop;
    }

    /// <summary>逐槽声明结论（唯一解析产物的原样保留）。</summary>
    public UiFrameSpecPlan Slots { get; }

    /// <summary>诊断/无槽上下文用的代表规格（逐槽中最严的一档）。</summary>
    public SurfaceGlassSpec FrameSpec { get; }

    /// <summary>有声明组时需要建累加器的窗口规格；无声明组 ⇒ null（不建分层）。</summary>
    public SurfaceGlassSpec? LayeredSpec { get; }

    /// <summary>本帧像素后端（帧入口定稿）。</summary>
    public ISurfaceRenderBackend Backend { get; }

    /// <summary>窗口级玻璃规格（逐槽规格的上游：本帧所有槽都由它派生）。</summary>
    public SurfaceGlassSpec WindowSpec { get; }

    /// <summary>
    /// 窗口级「要不要背板」三事实（**决定性输入的唯一落盘形态**）。
    /// <para>为什么必须随计划带走：<see cref="SurfaceGlassSpec.EmitsBackdrop"/> 是本帧玻璃能否兑现的**唯一否决点**，
    /// 但它是三个与（是否玻璃 / 是否被材质主动关闭 / 本档是否还有背板型光学）的合取，
    /// 单看一个布尔无法回答「卡在哪一项」。逐槽裁决只消费这个布尔，不保留来源 ⇒ 帧行只能印出下游的 alpha 码。
    /// 本字段与 <see cref="TransparencyGate.ResolveFrameSpecs"/> 读的是同一次 <see cref="SurfaceGlassOpticsPolicy.Describe"/> 结果，不重算。</para>
    /// </summary>
    public SurfaceGlassBackdropFacts WindowBackdrop { get; }

    /// <summary>帧级原因（单一规格的原因，或 <c>mixed:g=…,f=…</c>）。</summary>
    public string Reason { get; }

    /// <summary>按槽取本帧规格（未登记 ⇒ 帧代表规格，不另造第二份）。</summary>
    /// <param name="slot">材质槽。</param>
    public SurfaceGlassSpec SpecFor(string slot)
        => _specs.TryGetValue(slot, out var spec) ? spec : FrameSpec;

    /// <summary>
    /// 逐槽规格解析（**生产调用点 = 1**）：产面槽集合 × 表行 × 帧事实 → 每槽规格。
    /// <para>本方法不做「玻璃/实心」帧判定：<see cref="TransparencyGate.ResolveFrameSpecs"/> 只回答
    /// 「该槽要不要背板」，<see cref="SurfaceSlotSpecResolver"/> 只把不要背板的槽映射到其材质声明形态。</para>
    /// <para>逐卡失败后的「该槽禁用玻璃」不在这里预判：规格表只表达**声明**，
    /// 运行期禁用由卡交付的槽级覆盖（<see cref="SurfaceGlassSpec.WithoutBackdrop"/>）承载。</para>
    /// </summary>
    public static SurfaceFrameCompositionPlan Build(
        SurfaceGatherFrame gather, IReadOnlyList<SurfaceCardGeometry> ordered, ISurfaceRenderBackend picked)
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
        // 唯一派生点：窗口级三事实在这里算一次，既作逐槽裁决的输入，也随计划带给帧行落盘。
        var windowBackdrop = SurfaceGlassOpticsPolicy.Describe(window);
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

        return new SurfaceFrameCompositionPlan(
            declarations, specs, realized, layeredSpec, picked, reason, window, windowBackdrop);
    }

    /// <summary>某个产面槽的已解析材质（取该槽第一张产面卡；找不到 ⇒ null）。</summary>
    public static ResolvedMaterial? MaterialOfSlot(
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

    /// <summary>
    /// 材质唯一来源（合成循环 / 合成门键 / 指针命中 / 帧计划四处输入完全相同）。
    /// <para>故四处共用本表达式；若将来某处改用别的输入面，必须先登记 cross-ref，禁在本处加分支。</para>
    /// </summary>
    public static ResolvedMaterial? MaterialOf(SurfaceGatherFrame gather, SurfaceDecorEntry entry)
        => gather.Plan.FaceResolutions.Of(entry.MaterialSlot)?.Source;

    /// <summary>本帧产面槽（去重，保持层序）：不产面角色（host/nested/leaf/stream）不参与玻璃判定。</summary>
    public static List<string> PaintedSlotsOf(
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
}
