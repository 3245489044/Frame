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
    private static long _layerLinesEmitted;
    private static long _layerLinesFolded;
    private static long _composedLinesEmitted;
    private static long _composedLinesFolded;

    /// <summary><see cref="SurfaceBackendSelector.Select"/> 因 <c>gather.Light is null</c> 直落 CPU 的次数。</summary>
    public static long LightNullCpuPicks => SurfaceBackendSelector.LightNullCpuPicks;

    /// <summary>分层被「整帧玻璃未兑现」关闭的次数（每次进入关闭期计 1 次）。</summary>
    public static long LayeredDisableTriggers => SurfaceLayeredBackoff.DisableTriggers;

    /// <summary>关闭期冷却满后重新试探分层的次数（试探帧再未兑现，冷却翻倍）。</summary>
    public static long LayeredFallbackRetries => SurfaceLayeredBackoff.FallbackRetries;

    /// <summary>
    /// 引擎调用返回「readback 未就绪」瞬态原因的**尝试**次数（<c>frame-not-ready</c> / <c>readback-backlogged</c>）。
    /// <para>**不是第二本账**：<see cref="SurfaceReason.CardFaceFallback"/> 记的是「结果（这张卡最终由 CPU 出图）」，
    /// 本计数记的是「原因（引擎这一拍为什么没给面）」。两者分母不同：CPU 也失败的卡只进本计数。</para>
    /// <para>**只统计请求过引擎的卡**：整帧实心拍（CPU 主后端）的原因码不是引擎返回值，因此不进本计数。</para>
    /// **进程级累计（跨窗口共享，无重置入口）**。
    /// </summary>
    public static long EngineReadbackNotReadyBeats => SurfaceCardDelivery.EngineReadbackNotReadyBeats;

    /// <summary>
    /// 帧内换了后端的帧数（进程级累计）。修复后恒为 0：本帧后端在帧入口定稿，
    /// 任何一卡换后端都会记账（载体 = <see cref="SurfaceFrameAssembler.FramesWithBackendSwitch"/>）。
    /// <para>名称保留是为了既有诊断/门禁读取面不变；语义已从「短路卡数」改为「帧内后端切换帧数」。</para>
    /// </summary>
    public static long EngineShortCircuitCards => SurfaceFrameAssembler.FramesWithBackendSwitch;

    /// <summary>本进程实际执行完整合成的次数（被前置闸跳过的帧不计；账本见 <see cref="SurfaceComposeLedger"/>）。</summary>
    public static long ComposeCalls => SurfaceComposeLedger.Composed;

    /// <summary>
    /// 本拍恢复事实（**唯一来源** = 恢复状态；宿主不得从快照/降级集合重算）。
    /// <para>回答「还要不要再造一拍」的输入：缺面、页场/玻璃恢复信号、槽禁用、像素滞后。</para>
    /// </summary>
    public SurfaceFrameRecoveryFacts RecoveryFacts => _recovery.Facts;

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

    /// <summary>
    /// 最近一次完整合成的玻璃兑现等级（唯一写入点 = 合成出口）：健康面/断言读它，不再从
    /// backend+blur+降级条数二次推断「本帧到底有没有玻璃像素」。
    /// </summary>
    private static string _lastGlassFidelity = GlassFidelityUnknown;

    private static int _lastMissingFaces;
    private static string _lastFaceAbsence = SurfaceFaceAbsenceCounts.Empty.Render();

    // 逐槽玻璃结论（最近一次完整合成）：周期账直接读它回答「每槽为什么没进玻璃」。
    // 与 surface.frame.composed 的 glassSlots 同源（同一次 DescribeGlassSlots 产出），不是第二套判定。
    private static string _lastGlassSlots = "-";
    private static string _lastGlassSlotOffReasons = "-";
    private static int _lastGlassSlotOn;
    private static int _lastGlassSlotOff;

    /// <summary>最近一次完整合成的逐槽玻璃结论（<c>slot:T档/通道/backdrop=on|off/optics=…[/reason=…]</c>，<c>;</c> 连接）。</summary>
    public static string LastGlassSlots => Volatile.Read(ref _lastGlassSlots) ?? "-";

    /// <summary>最近一次完整合成里 <c>backdrop=off</c> 槽的原因分布（<c>reason:N;reason:M</c>；无关闭槽 ⇒ <c>-</c>）。</summary>
    public static string LastGlassSlotOffReasons => Volatile.Read(ref _lastGlassSlotOffReasons) ?? "-";

    /// <summary>最近一次完整合成里 <c>backdrop=on</c> 的槽数。</summary>
    public static int LastGlassSlotOn => Volatile.Read(ref _lastGlassSlotOn);

    /// <summary>最近一次完整合成里 <c>backdrop=off</c> 的槽数。</summary>
    public static int LastGlassSlotOff => Volatile.Read(ref _lastGlassSlotOff);

    /// <summary>最近一次完整合成的缺面卡数（健康面读侧；与 <see cref="LastGlassFidelity"/> 同为出口事实）。</summary>
    public static int LastMissingFaces => Volatile.Read(ref _lastMissingFaces);

    /// <summary>最近一次完整合成的缺面环节分布（<c>notSubmitted=..,submittedNotRead=..,…</c>）。</summary>
    public static string LastFaceAbsence => Volatile.Read(ref _lastFaceAbsence) ?? string.Empty;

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

    /// <summary>本进程累计实际落盘的 `surface.backdrop.layer` 行数（削减验收用；日志自身不能当证据）。</summary>
    public static long LayerLinesEmitted => Interlocked.Read(ref _layerLinesEmitted);

    /// <summary>本进程累计被聚合掉的 `surface.backdrop.layer` 行数（未调用 Logger 的次数）。</summary>
    public static long LayerLinesFolded => Interlocked.Read(ref _layerLinesFolded);

    /// <summary>本进程累计实际落盘的 `surface.frame.composed` 行数。</summary>
    public static long ComposedLinesEmitted => Interlocked.Read(ref _composedLinesEmitted);

    /// <summary>本进程累计被采样折叠的 `surface.frame.composed` 行数。</summary>
    public static long ComposedLinesFolded => Interlocked.Read(ref _composedLinesFolded);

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

    /// <summary>光学场 CommitFrame 失败帧数（累计；Fail 不阻断合成，但仍按零容忍可见化）。</summary>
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
    /// 本帧**兑现视图**（E1）：`T2/cpu/optics=blur` 一类机器可读名。
    /// <para>档位取本帧最严卡的选层档；算路取「实际出像素的卡」；光学项取该算路的交付表
    /// （混合帧取 CPU 与 Engine 的共同兑现项，缺表 ⇒ <c>unknown</c>，不冒充全兑现）。</para>
    /// <para>分母 = 真正产面的卡（renderable − missing）：无面卡既不产引擎像素也不产 CPU 像素，
    /// 把它们算进分母会把「有卡无像素」抬成 engine 兑现（ERR-03）。</para>
    /// <para><paramref name="backdropPixelsWanted"/> 为 false 时（窗口级已判定不采背板像素）直接给
    /// <c>optics=none</c>：此时 <see cref="SurfaceGlassDegradationLedger.WithoutBackdrop"/> 已把交付表清空，
    /// 若照常读表只会得到 <c>unknown</c>，同一行里就出现「optics 未知」与「glassBackdrop.stripped 已列出全部摘除项」
    /// 的自相矛盾。判据与 <see cref="FidelityOf"/> 共用同一个入参，不另设第二处推断。</para>
    /// </summary>
    private static string DescribeRealizedGlass(
        GlassTier tier, SurfaceGlassSpec? spec, SurfaceBackendKind backendKind,
        int renderableCards, int missingFaces, bool backdropPixelsWanted)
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

        var optics = !backdropPixelsWanted
            ? SurfaceGlassDeliveryView.OpticsNone
            : DeliveredFeaturesOf(spec, compute) is { } delivered
                ? SurfaceGlassDeliveryView.OpticsTextOf(delivered)
                : SurfaceGlassDeliveryView.OpticsUnknown;
        return SurfaceGlassDeliveryView.FormatName(tier, compute, optics);
    }

    /// <summary>
    /// 逐槽结论（「走了哪条通道、开了哪几项光学」）：每个产面槽各一段，
    /// <c>&lt;slot&gt;:&lt;T档&gt;/&lt;通道&gt;/backdrop=&lt;on|off&gt;/optics=&lt;…&gt;</c>，以 <c>;</c> 连接；无产面槽 ⇒ <c>-</c>。
    /// <para>读本拍**实际**生效的逐槽规格（声明计划 × 运行期槽覆盖），光学项取该通道兑现表的 <c>Delivered</c>：
    /// 因此「槽被就地禁用」会显示 <c>backdrop=off/optics=none</c>，而不是窗口代表规格的声明值。</para>
    /// </summary>
    /// <param name="plan">本帧逐槽声明计划（唯一解析产物）。</param>
    /// <param name="ordered">本帧卡片（用于取产面槽集合）。</param>
    /// <param name="gather">聚拢事实（槽名/角色来源）。</param>
    /// <param name="overrides">本拍运行期槽覆盖（槽禁用后的回退形态）。</param>
    /// <param name="backend">本帧实际后端（决定通道路径与兑现表）。</param>
    private static string DescribeGlassSlots(
        SurfaceFrameCompositionPlan plan, IReadOnlyList<SurfaceCardGeometry> ordered, SurfaceGatherFrame gather,
        Dictionary<string, SurfaceGlassSpec> overrides, SurfaceBackendKind backend)
    {
        var slots = SurfaceFrameCompositionPlan.PaintedSlotsOf(gather, ordered);
        if (slots.Count == 0)
        {
            PublishGlassSlotAccount("-", 0, 0, "-");
            return "-";
        }

        var compute = backend == SurfaceBackendKind.Cpu ? SurfaceGlassCompute.Cpu : SurfaceGlassCompute.Engine;
        var channel = backend == SurfaceBackendKind.Cpu
            ? SurfaceGlassDeliveryView.ComputeCpu
            : SurfaceGlassDeliveryView.ComputeEngine;

        var builder = new StringBuilder();
        var offReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        var offReasonOrder = new List<string>();
        var onSlots = 0;
        var offSlots = 0;
        foreach (var slot in slots)
        {
            if (builder.Length > 0) builder.Append(';');
            var spec = SlotSpecFor(plan, slot, overrides);
            builder.Append(slot).Append(':').Append(SurfaceGlassDeliveryView.TierToken(spec.Tier))
                .Append('/').Append(channel);
            if (!spec.EmitsBackdrop)
            {
                // F9：关闭原因必须随槽落盘，否则「为什么这槽没玻璃」只能靠外推（与 reason= 同源）。
                var reason = SanitizeSlotReason(spec.Reason);
                offSlots++;
                if (!offReasons.TryGetValue(reason, out var count)) offReasonOrder.Add(reason);
                offReasons[reason] = count + 1;
                builder.Append("/backdrop=off/optics=").Append(SurfaceGlassDeliveryView.OpticsNone)
                    .Append("/reason=").Append(reason);
                continue;
            }

            onSlots++;
            var delivered = spec.DeliveryOf(compute)?.Delivered;
            builder.Append("/backdrop=on/optics=")
                .Append(delivered is null
                    ? SurfaceGlassDeliveryView.OpticsUnknown
                    : SurfaceGlassDeliveryView.OpticsTextOf(delivered));
        }

        var reasons = new StringBuilder();
        foreach (var reason in offReasonOrder)
        {
            if (reasons.Length > 0) reasons.Append(';');
            reasons.Append(reason).Append(':').Append(offReasons[reason].ToString(CultureInfo.InvariantCulture));
        }

        var slotsText = builder.ToString();
        PublishGlassSlotAccount(slotsText, onSlots, offSlots, reasons.Length == 0 ? "-" : reasons.ToString());
        return slotsText;
    }

    /// <summary>
    /// 窗口级「要不要背板」三事实的落盘形态（**唯一渲染点**）：
    /// <c>glass=0|1,needs=0|1,optics=0|1,suppressed=0|1,stripped=&lt;blur+…|none&gt;</c>。
    /// <para>为什么必须在**帧结论行**（Info，结论闸）而不只放在 <c>surface.capability</c>（Debug）：
    /// <see cref="SurfaceGlassSpec.EmitsBackdrop"/> 是四个条件的合取
    /// （是玻璃 ∧ 材质未主动关背板 ∧ 准入放行 ∧ 本档还有背板型光学），而逐槽结论只消费合取后的布尔。
    /// 取证级（<c>no-trace</c>）运行时 Debug 行不落盘，帧行唯一可读的玻璃原因只剩下游 alpha 码
    /// ⇒「为什么整窗没有玻璃」无法从日志复算（实测 2026-12-11 14:26 run：`glass=T2` + 全槽 `backdrop=off`）。
    /// 本字段只补「合取结果与哪一项关的」，声明细节（effects/limiter/ledger）仍只在能力行，不重复。</para>
    /// <para>三布尔与 <c>stripped</c> 同取一次 <see cref="SurfaceGlassOpticsPolicy.Describe"/> 结果，不重算。</para>
    /// </summary>
    /// <param name="facts">窗口级背板三事实。</param>
    /// <param name="window">窗口级玻璃规格（只取「材质是否主动关背板」）。</param>
    private static string DescribeWindowBackdrop(SurfaceGlassBackdropFacts facts, SurfaceGlassSpec window)
    {
        var stripped = SurfaceGlassDeliveryView.OpticsTextOf(facts.Stripped);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"glass={(facts.IsGlass ? 1 : 0)},needs={(facts.NeedsBackdropPixels ? 1 : 0)},optics={(facts.HasBackdropOptics ? 1 : 0)},suppressed={(window.BackdropSuppressed ? 1 : 0)},stripped={stripped}");
    }

    /// <summary>逐槽玻璃结论的周期账投影（与 <see cref="DescribeGlassSlots"/> 同一份结果，不重算）。</summary>
    private static void PublishGlassSlotAccount(string slots, int onSlots, int offSlots, string offReasons)
    {
        Volatile.Write(ref _lastGlassSlots, slots);
        Volatile.Write(ref _lastGlassSlotOn, onSlots);
        Volatile.Write(ref _lastGlassSlotOff, offSlots);
        Volatile.Write(ref _lastGlassSlotOffReasons, offReasons);
    }

    /// <summary>槽原因令牌化：`glassSlots` 以 <c>;</c> 分段、<c>:</c> 分槽名与内容，原因值不得携带这些分隔符。</summary>
    private static string SanitizeSlotReason(string reason)
    {
        if (string.IsNullOrEmpty(reason)) return "-";
        var builder = new StringBuilder(reason.Length);
        foreach (var ch in reason)
            builder.Append(ch is ';' or ':' or '/' or ',' or '|' or ' ' ? '_' : ch);
        return builder.ToString();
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
}
