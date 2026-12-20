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
/// <para>观测所有权（I9）：生产侧只往 <see cref="FrameLedger"/> 记账；<see cref="Capture"/> 是**唯一消费者**，
/// 因此不存在「谁先跑谁吃掉观测」的双入口竞态。</para>
/// <para>写面唯一由布局投影承担；本入口只读、不写界面（禁第二写者）。</para>
/// </summary>
internal static class UiKernelEntry
{
    private static readonly ConditionalWeakTable<Control, UiTransaction> Transactions = new();
    private static FrameFacts? _lastFacts;
    private static string? _lastFactsSignature;
    private static readonly object LayoutPendingGate = new();
    private const string AllScopeKey = "(all)";
    private static readonly Dictionary<string, int> LayoutRemainingByScope = new(StringComparer.Ordinal);

    /// <summary>本帧观测账（唯一观测载体；消费点与复位共用同一实例）。</summary>
    internal static UiObservationLedger FrameLedger { get; } = new();

    /// <summary>事实出口（唯一日志投影点）：帧事实只经本委托落到 <c>ui_frame_facts</c>。</summary>
    private static readonly UiFactSink FactsSink = new(EmitFrameFacts, null);

    /// <summary>当前未收敛布局实体总数（按 scope 最近终裁求和；供启动健康快照读取）。</summary>
    internal static int LayoutPendingCount
    {
        get
        {
            lock (LayoutPendingGate)
            {
                // 全量聚合账存在时它就是真值（含所有 scope），不得再与分 scope 条目相加（否则双重计数）。
                if (LayoutRemainingByScope.TryGetValue(AllScopeKey, out var all)) return all;
                var total = 0;
                foreach (var value in LayoutRemainingByScope.Values) total += value;
                return total;
            }
        }
    }

    /// <summary>首帧布局健康判据：无未收敛实体即 ready（供 MainForm_SurfaceFrameHealth/断言面消费）。</summary>
    internal static bool LayoutReady => LayoutPendingCount == 0;

    /// <summary>未收敛 scope 摘要（scope=remaining；空串 = 全部收敛）。</summary>
    internal static string LayoutPendingScopes
    {
        get
        {
            lock (LayoutPendingGate)
            {
                if (LayoutRemainingByScope.Count == 0) return string.Empty;
                var parts = new List<string>(LayoutRemainingByScope.Count);
                foreach (var pair in LayoutRemainingByScope.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
                    parts.Add(pair.Key + "=" + pair.Value);
                return string.Join(",", parts);
            }
        }
    }

    /// <summary>投影完成回执（M1 对账面）：投影层与帧内核各自观测同一棵控件树，两个数必须可对账。</summary>
    internal static void RecordProjection(LayoutProjectionStats stats) => FrameLedger.RecordProjection(stats);

    /// <summary>布局结算裁决（收敛结论的唯一写入口；日志面只投影它）。</summary>
    internal static void RecordLayoutVerdict(string scope, int passes, int remaining, bool converged)
    {
        FrameLedger.RecordLayoutVerdict(scope, passes, remaining, converged);
        var scopeKey = string.IsNullOrEmpty(scope) ? AllScopeKey : scope;
        lock (LayoutPendingGate)
        {
            if (remaining <= 0 && converged)
            {
                // 全量聚合归零 ⇒ 所有分 scope 账目必然同时归零，一并清掉避免旧 scope 残余。
                if (scopeKey == AllScopeKey) LayoutRemainingByScope.Clear();
                else LayoutRemainingByScope.Remove(scopeKey);
            }
            else
            {
                LayoutRemainingByScope[scopeKey] = Math.Max(0, remaining);
            }
        }
    }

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
    /// 渲染事务完成后的事实采集：每帧恰一条事实（与是否有变更无关）。
    /// <para>本方法是本帧观测的唯一消费者；异常不得影响主渲染路径。</para>
    /// </summary>
    internal static void Capture(string scope)
    {
        // 上一次 Capture 未走到 Consume 时，finally 已清空 orphan；这里不能先 Reset，
        // 因为布局/主题生产者在本次 Capture 之前就已完成记账。
        // checkpoint 用于区分「Consume 前失败」与「Consume 后 Emit 失败」：后者已经 Reset，
        // 不能再清掉 Consume 之后由下一 scope/新事务写入的观测。
        var checkpoint = FrameLedger.ConsumeVersion;
        try
        {
            var root = RootProvider?.Invoke() ?? Form.ActiveForm;
            if (root is null || root.IsDisposed || !root.IsHandleCreated)
                return;

            var transaction = Transactions.GetValue(
                root, _ => new UiTransaction(
                    FactsSink, GeometrySource, MaterialSource, FrameLedger, readObservations: true));
            transaction.Run(root, scope);
        }
        catch (Exception)
        {
            // 影子期契约：只读旁路，异常即丢弃本帧，不改变主路径行为。
        }
        finally
        {
            try
            {
                if (FrameLedger.ConsumeVersion == checkpoint)
                    FrameLedger.Reset();
            }
            catch (Exception)
            {
                // 清账同样属于影子旁路，不得反噬主渲染。
            }
        }
    }

    /// <summary>测试/诊断用：清空帧账（不触碰任何界面）。</summary>
    internal static void Reset()
    {
        _lastFacts = null;
        _lastFactsSignature = null;
        FrameLedger.Reset();
        lock (LayoutPendingGate) LayoutRemainingByScope.Clear();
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
        var observed = facts.Observed;
        var scopeKey = string.IsNullOrEmpty(scope) ? "(all)" : scope;
        // 发射门闩：空拍/同指纹（仅测量计数未变）不重复落 Info；有实质变更（changed/totalChanged>0）强制落一条。
        var verdict = observed.LayoutVerdict;
        var force = facts.Changed > 0 || observed.Projection.TotalChanged > 0;

        // R7 空拍闸：passes=0 / targets=0 / 未收敛 = 「这一趟什么都没做」；首帧与降级状态变化除外。
        var emptyBeat = verdict.Passes == 0
                        && observed.Projection.Targets == 0
                        && !verdict.Converged
                        && observed.LayoutScopes.Count == 0
                        && !observed.Projection.Converged;
        var signature = scopeKey
            + "|" + facts.Changed + "|" + facts.Degraded + "|" + FormatCounts(facts.DegradedByReason)
            + "|" + verdict.Passes + "|" + verdict.Remaining + "|" + (verdict.Converged ? "1" : "0")
            + "|" + observed.Projection.TotalChanged + "|" + (observed.Projection.Converged ? "1" : "0")
            + "|" + observed.Theme.Changed + "|" + observed.Theme.Viewers + "|" + observed.Theme.Glass
            + "|" + observed.Anchor.Inside + "|" + observed.Anchor.Landed + "|" + observed.Anchor.Fallback;
        // 空拍判据只比「本帧签名」：旧实现比 _lastFacts 对象，而该对象在别的读取路径也会被改写，
        // 导致同为空拍、降级计数相同的两帧仍落两行（2026-11-30 ui_frame_facts 空拍实证）。
        if (emptyBeat && !force && string.Equals(signature, _lastFactsSignature, StringComparison.Ordinal))
            return;

        if (!SurfaceLogEmission.ShouldEmitOnShape(
                SurfaceLogEmission.UiFrameFactsKey, scopeKey, signature, force))
        {
            _lastFactsSignature = signature;
            return;
        }

        _lastFactsSignature = signature;
        _lastFacts = facts;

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
            // 收敛结论只投影 LayoutVerdict（写面结算的唯一裁决）；投影稳定位单独成字段，禁同名两义。
            layoutScope = verdict.Observed ? verdict.Scope : "-",
            layoutPasses = verdict.Passes,
            layoutRemaining = verdict.Remaining,
            layoutConverged = verdict.Converged,
            projectionPasses = observed.Projection.Passes,
            targets = observed.Projection.Targets,
            totalChanged = observed.Projection.TotalChanged,
            projectionStable = observed.Projection.Converged,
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
