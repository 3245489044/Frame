#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Forms;
using FrontEndDriven.Diagnostics;
using Modules.Frameworks.LayoutKernel.Diagnostics;
using Share.SurfacePaint.Compat;

namespace FrontEndDriven.Kernel;

/// <summary>
/// 帧内核入口：一次渲染事务完成后采集一帧，只读、不写界面；
/// 事实经唯一出口 <c>ui_frame_facts</c> 落账（明细键保持 Debug）。
/// <para>观测所有权（I9）：生产侧只往 <see cref="FrameLedger"/> 记账；<see cref="Capture"/> 是**唯一消费者**
/// （写面事务 <see cref="ApplyNow"/> 不读观测），因此不存在「谁先跑谁吃掉观测」的双入口竞态。</para>
/// <para>事实出口与写面开关解耦：<see cref="Capture"/> 恒落账，是否写界面由 <see cref="ApplyInProjection"/> 决定。</para>
/// </summary>
internal static class UiKernelEntry
{
    private static readonly ConditionalWeakTable<Control, UiTransaction> Transactions = new();
    private static readonly UiFactSink SilentSink = new(null, null);
    private static FrameFacts? _lastFacts;

    /// <summary>本帧观测账（唯一观测载体；消费点与复位共用同一实例）。</summary>
    internal static UiObservationLedger FrameLedger { get; } = new();

    /// <summary>事实出口（唯一日志投影点）：帧事实只经本委托落到 <c>ui_frame_facts</c>。</summary>
    private static readonly UiFactSink FactsSink = new(EmitFrameFacts, null);

    /// <summary>投影完成回执（M1 对账面）：投影层与帧内核各自观测同一棵控件树，两个数必须可对账。</summary>
    internal static void RecordProjection(LayoutProjectionStats stats) => FrameLedger.RecordProjection(stats);

    /// <summary>布局结算耗时（每块一个 Stopwatch；与逐类型采样窗口无关，单调可复算）。</summary>
    internal static void RecordCompute(double elapsedMs) => FrameLedger.RecordCompute(elapsedMs);

    /// <summary>叶控件原生高度回流累计数。</summary>
    internal static void RecordLeafCalibrations(long count) => FrameLedger.RecordLeafCalibrations(count);

    /// <summary>主题绑定载荷字节（绑定事实；与推送量分字段，禁互相覆盖）。</summary>
    internal static void RecordThemeBind(int payloadBytes) => FrameLedger.RecordThemeBind(payloadBytes);

    /// <summary>玻璃兑现终态（profile|effectiveTier|blur；无玻璃记 skipped 原因）。</summary>
    internal static void RecordThemeGlass(string glass) => FrameLedger.RecordThemeGlass(glass);

    /// <summary>主题推送批量回执：viewers=0 ⇒ 未推（内容未变），推送字节必须为 0。</summary>
    internal static void RecordThemePush(int payloadBytes, int viewers) => FrameLedger.RecordThemePush(payloadBytes, viewers);

    /// <summary>锚点终态 → 事实（进程级终态由 <see cref="SkinDiagnostics"/> 单写，此处只读最新）。</summary>
    internal static AnchorFacts CurrentAnchorFacts()
    {
        var state = SkinDiagnostics.CurrentAnchorState;
        return state.Observed
            ? new AnchorFacts(state.Inside, state.Landed, state.Fallback, state.Coords)
            : AnchorFacts.None;
    }

    /// <summary>可选根提供者；未注册时回退 <see cref="Form.ActiveForm"/>（仅 UI 线程可用）。</summary>
    internal static Func<Control?>? RootProvider { get; set; }

    /// <summary>目标几何来源（M3 接线点）；未注入时 Plan 退化为快照差异。</summary>
    internal static IUiGeometrySource GeometrySource { get; private set; } = NullGeometrySource.Instance;

    /// <summary>材质/降级来源（对偶几何来源）。默认空来源（Kernel 只持接口）；
    /// 由 Paint 层在组合端口 <c>SkinDecorator.ConfigureFrameSources</c> 单点安装，测试可替换。</summary>
    internal static IUiMaterialSource MaterialSource { get; set; } = NullMaterialSource.Instance;

    private static readonly MapGeometrySource MapSource = new();

    /// <summary>
    /// 投影阶段注入本帧目标几何（M3 接线：只此一个调用点）。
    /// 传入空集合等价于清空；不清空则沿用上帧目标（差异会持续被计划检出）。
    /// </summary>
    internal static void SetTargets(IReadOnlyDictionary<Control, UiRect> targets)
    {
        MapSource.SetTargets(targets);
        GeometrySource = MapSource;
    }

    /// <summary>最近一次事实账（诊断/测试读面；不参与决策）。</summary>
    internal static FrameFacts? LastFacts => _lastFacts;

    /// <summary>
    /// M3 写面切换开关：为 true 时由 <see cref="ApplyNow"/> 成为 <c>Control.Bounds</c> 的唯一写者，
    /// 同时必须移除 <c>LayoutProjector</c> 内的 ApplyBounds 物理写（否则两个写者）。
    /// <para>M4 判据：本字段删除（命中 = 0）。</para>
    /// </summary>
    internal static readonly bool ApplyInProjection = false;

    /// <summary>
    /// 以 Kernel 为唯一写者执行一次 Apply（Collect → Plan → Apply → Present → Commit）。
    /// <para>只在 <see cref="ApplyInProjection"/> 为 true 后由投影入口调用；返回值 = 是否执行。</para>
    /// <para>写面事务不读观测（<c>readObservations: false</c>）：观测只允许被事实出口消费一次。</para>
    /// </summary>
    internal static bool ApplyNow(Control root, string scope)
    {
        if (root is null || root.IsDisposed || !root.IsHandleCreated)
            return false;

        try
        {
            var transaction = new UiTransaction(
                SilentSink, applyEnabled: true, GeometrySource, MaterialSource, FrameLedger, readObservations: false);
            _lastFacts = transaction.Run(root, scope);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 渲染事务完成后的事实采集：每帧恰一条事实（与是否有变更无关）。
    /// <para>本方法是本帧观测的唯一消费者；异常不得影响主渲染路径。</para>
    /// </summary>
    internal static void Capture(string scope)
    {
        try
        {
            var root = RootProvider?.Invoke() ?? Form.ActiveForm;
            if (root is null || root.IsDisposed || !root.IsHandleCreated)
                return;

            var transaction = Transactions.GetValue(
                root, _ => new UiTransaction(
                    FactsSink, applyEnabled: false, GeometrySource, MaterialSource, FrameLedger, readObservations: true));
            transaction.Run(root, scope);
        }
        catch (Exception)
        {
            // 影子期契约：只读旁路，异常即丢弃本帧，不改变主路径行为。
        }
    }

    /// <summary>测试/诊断用：清空帧账（不触碰任何界面）。</summary>
    internal static void Reset()
    {
        _lastFacts = null;
        FrameLedger.Reset();
        RootProvider = null;
        MapSource.Clear();
        GeometrySource = NullGeometrySource.Instance;
        MaterialSource = NullMaterialSource.Instance;
    }

    /// <summary>
    /// 事实出口（唯一日志投影点）：<c>ui_frame_facts</c> 的字段集 = 模板占位符集（检查7 双向一致）。
    /// <para>字段一次性定义完整（含降级/主题/锚点），禁后续原地增删：改占位符须新开 msgId。</para>
    /// </summary>
    private static void EmitFrameFacts(FrameFacts facts, string scope, string transactionId)
    {
        _lastFacts = facts;
        var observed = facts.Observed;
        var scopeKey = string.IsNullOrEmpty(scope) ? "(all)" : scope;
        // 发射门闩：空拍/同指纹（仅测量计数未变）不重复落 Info；有实质变更（changed/totalChanged>0）强制落一条。
        var signature = scopeKey
            + "|" + facts.Changed + "|" + facts.Degraded + "|" + FormatCounts(facts.DegradedByReason)
            + "|" + observed.Projection.Passes + "|" + observed.Projection.TotalChanged
            + "|" + (observed.Projection.Converged ? "1" : "0")
            + "|" + observed.Theme.Changed + "|" + observed.Theme.Viewers + "|" + observed.Theme.Glass
            + "|" + observed.Anchor.Inside + "|" + observed.Anchor.Landed + "|" + observed.Anchor.Fallback;
        var force = facts.Changed > 0 || observed.Projection.TotalChanged > 0;
        if (!Common.Diagnostics.LogEmissionGate.ShouldEmitChanged("fde:ui_frame_facts|" + scopeKey, signature, 0, force))
            return;

        FrontEndDrivenLog.Log("ui_frame_facts", new
        {
            scope = scopeKey,
            controls = facts.Controls,
            projected = facts.Projected,
            changed = facts.Changed,
            degraded = facts.Degraded,
            layoutMs = observed.LayoutMs,
            planMs = DurationMs(facts, "plan"),
            appliedMs = DurationMs(facts, "apply"),
            passes = observed.Projection.Passes,
            targets = observed.Projection.Targets,
            totalChanged = observed.Projection.TotalChanged,
            converged = observed.Projection.Converged,
            leafCalibrations = observed.LeafCalibrations,
            degradedByReason = FormatCounts(facts.DegradedByReason),
            degradedSamples = facts.DegradedSamples,
            themeChanged = observed.Theme.Changed,
            themeBytes = observed.Theme.Bytes,
            themeViewers = observed.Theme.Viewers,
            themeGlass = observed.Theme.Glass,
            anchorInside = observed.Anchor.Inside,
            anchorLanded = observed.Anchor.Landed,
            anchorFallback = observed.Anchor.Fallback,
            anchorCoords = observed.Anchor.Coords,
        });
    }

    private static double DurationMs(FrameFacts facts, string key)
        => facts.DurationsMs.TryGetValue(key, out var value) ? Math.Round(value, 1) : 0;

    private static string FormatCounts(IReadOnlyDictionary<string, int> counts)
    {
        if (counts.Count == 0) return "-";
        var text = new StringBuilder();
        foreach (var pair in counts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (text.Length > 0) text.Append(',');
            text.Append(pair.Key).Append('=').Append(pair.Value);
        }

        return text.ToString();
    }

}
