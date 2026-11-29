#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Common.Diagnostics;
using ECS.Bridge;
using ECS.Core;
using FrontEndDriven.Abstractions;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.Shared.Utils;
using Modules.Frameworks.LayoutKernel.Geometry;
using Modules.Frameworks.LayoutKernel.Scheduling;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 布局投影器（LayoutProjector）：对 scope 做「仅 Bounds」差异投影——布局重排的唯一物理写入出口。
/// 与内容投影（WinFormApplier.Apply / ApplySnapshot）彻底分离：
///   不重挂父链、不重放属性、不重置选中态、不跑全局审计，
///   也不写内容 AppliedSnapshotRegistry（以物理控件 Bounds 为基线 → 每次重排只对实际变化的实体 SetBounds，永不污染内容差异快照）。
/// 坐标（R1·纯 ECS）：ComputedLayoutComponent 为全局 form 相对（ECS 原生语义，含宿主偏移），
/// 父相对 = cl(E) - cl(ECS父)（父原点取自 ECS 父实体 ComputedLayout / root 的 HostBasisComponent），不读物理父链 → 确定性、幂等、首遍即正确。
/// 原生接管（dock/anchor）实体跳过——由 WinForms 原生布局引擎随宿主缩放，无需框架投影。
/// 分割容器：尺寸变化时按 SplitterRatio 重算 SplitterDistance（面板随之缩放，面板内子 scope 经宿主 Resize 自触发重排）。
/// </summary>
public sealed class LayoutProjector : ILayoutProjectionSink
{
    private static int _projectionDepth;

    /// <summary>
    /// 投影进行中（跨 Ports 的 splitter 回写闸门）：投影内的 SetSplitterDistance 属程序化写入，
    /// 不得经 SplitterMoved 回写比例——尤其当物理宽度与 ECS 宽度尚未收敛时，
    /// distance/旧物理宽 会把配置比例固化成一个失真值（App 启动后二次 Resize 即触发）。
    /// </summary>
    public static bool IsProjectionInProgress => _projectionDepth > 0;

    private readonly EntityManager _entityManager;
    private readonly ControlPool _controlPool;
    private readonly ISplitterAdapter _adapter;

    /// <summary>物理基准回流通道（ECS 基准与物理尺寸脱钩时唯一的反向写入口）。</summary>
    private readonly BasisFeedbackChannel _basisFeedback;

    /// <summary>候选索引（成员唯一真源）：收敛循环内不再重复全局枚举与排序。</summary>
    private readonly LayoutCandidateIndex _index;

    // 首显回归取证 D4/D5（一次性）：每个 scope 只在前两次投影调用逐实体采样，避免逐帧刷屏。
    private readonly Dictionary<string, int> _diagProjectCalls = new(StringComparer.OrdinalIgnoreCase);

    // 逐控件判定四字段单源取证（默认开，FILEDRIVEN_PERF_TRACE=0 关闭）：同一控件再次出现相同
    // (call,pass,skipped,marker) ⇒ duplicate=true。
    // 判读口径（不再靠人肉推理）：call 同、pass 1/2、skipped false/true = 同一调用两趟；
    // call 1/2、pass 同、skipped true/true = 两轮 Reflow 的零产出投影；四字段全同且 duplicate=true = 纯重复打印。
    private readonly Dictionary<string, DecisionStamp>? _decisionStamps =
        PerfTrace.DecisionTraceEnabled ? new Dictionary<string, DecisionStamp>(StringComparer.Ordinal) : null;

    /// <summary>判定取证键上限（有界；超限整表清空，只丢重复比对起点，不丢本行事实）。</summary>
    private const int DecisionStampCapacity = 512;

    /// <summary>
    /// 单次投影调用内的逐控件诊断行上限（**唯一**行数上限）：判定取证（trace）与首显取证（legacy）
    /// 两条路径共用同一预算与同一常量。旧实现另有一个局部 <c>diagBudget = 40</c>，同一次调用两个 40，
    /// 且局部预算按「趟」重置、字段预算按「调用」重置，行数与窗口口径不一致。
    /// </summary>
    private const int DiagnosticRowBudgetPerCall = 40;

    /// <summary>本次投影调用剩余可发射的诊断行数（每条调用复位一次）。</summary>
    private int _diagRowBudget;

    // 取证行去重/限频统一经 Common.Diagnostics.LogEmissionGate（单一实现，有界）：
    // 旧实现用 3 个 HashSet 且键含 bounds/stamp（无界增长），且与日志层折叠策略重复。

    /// <summary>最近一次 ProjectScope 是否发生过基准回流（消费方需追加一轮重算）。</summary>
    private bool _needsReflowAfterProjection;

    private static string DisplayName(Control control)
        => DiagnosticLabel.Or(control.Name, DiagnosticLabel.Unnamed);

    /// <summary>最近一次投影度量（诊断/取证：遍数、目标数、实际变更数、是否收敛）。</summary>
    internal LayoutProjectionStats LastProjectionStats { get; private set; } = LayoutProjectionStats.Empty;

    /// <summary>基准脱钩判定次数（ECS 未变而物理尺寸不符；必须可数，不允许静默）。</summary>
    internal long BasisDecoupledCount { get; private set; }

    /// <summary>
    /// 叶控件原生高度回流累计次数（ComboBox/DateTimePicker/UpDownBase 的固定原生高，设计行为）。
    /// <para>逐条日志已降 Debug（默认不可见），本计数由 Info 级 <c>LayoutProjection_summary</c> 低频带出：
    /// 数量从 9 退化到 90 时，默认日志里的汇总行必须看得见。</para>
    /// </summary>
    internal long BasisLeafCalibrations { get; private set; }

    /// <summary>
    /// 声明比例超出物理可表达域、被 <see cref="SplitterMath.ResolveDistance"/> 夹取的结算次数。
    /// 0 = 所有配置比例均物理可表达；&gt;0 表示配置声明了写不进 SplitterDistance 的边界比例（夹取仍是收敛的正确目标）。
    /// </summary>
    internal long ClampedSplitterCount { get; private set; }

    /// <summary>基准回流成功次数（经 <see cref="BasisFeedbackChannel"/> 写回 ECS 基准）。</summary>
    internal long BasisCalibrationCount => _basisFeedback.CalibrationCount;

    /// <summary>本次投影是否触发了基准回流（接口契约：消费方需追加一轮重算）。</summary>
    public bool RequiresReflowAfterProjection => _needsReflowAfterProjection;

    private int RegisterDiagCall(string scope)
    {
        var n = _diagProjectCalls.TryGetValue(scope, out var prev) ? prev + 1 : 1;
        _diagProjectCalls[scope] = n;
        return n;
    }

    public LayoutProjector(EntityManager entityManager, ControlPool controlPool, ISplitterAdapter adapter)
        : this(entityManager, controlPool, adapter, null)
    {
    }

    /// <summary>
    /// 复用调用方（LayoutSystem）的候选索引：同一进程内只维护一份成员缓存与一次成员变更订阅，
    /// 避免「两个索引各自全量枚举 + 各自重建」的重复逻辑。
    /// </summary>
    internal LayoutProjector(
        EntityManager entityManager, ControlPool controlPool, ISplitterAdapter adapter, LayoutCandidateIndex? sharedIndex)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _controlPool = controlPool ?? throw new ArgumentNullException(nameof(controlPool));
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        _index = sharedIndex ?? new LayoutCandidateIndex(entityManager);
        _basisFeedback = new BasisFeedbackChannel(entityManager);
    }

    /// <summary>
    /// 对 scope 内比例/分割实体做 bounds-only 差异投影，返回实际变更实体数。
    /// <para>
    /// 全量（空 scope）不是「零投影」：唯一展开点为 <see cref="ProjectAllScopes"/>（逐 scope 投影后求和）。
    /// 旧实现此处直接 <c>return 0</c>——队列层把空串当全量、投影层当无目标，整条全量兜底在没有任何日志的情况下失效。
    /// </para>
    /// R2·收敛循环：单次重排内部迭代至无变化——父先子后投影后，子 ToParentRelative 换算基准（父当前物理位置）
    /// 在下一遍已被校正，故首遍读取的旧父位置在后续遍被修正，彻底消除「第一次拉伸错、第二次才正常」的首遍收敛缺陷。
    /// </summary>
    public int ProjectScope(string scope)
    {
        var changed = string.IsNullOrWhiteSpace(scope)
            ? ProjectAllScopes()
            : ProjectScopeCore(scope);

        // M1 对账面：投影层与帧内核观测同一棵控件树，两个计数必须可对账。
        FrontEndDriven.Kernel.UiKernelEntry.RecordProjection(LastProjectionStats.Targets, changed);
        return changed;
    }

    /// <summary>
    /// 全量投影的唯一展开点：对每个「有候选实体」的 scope 各跑一次 <see cref="ProjectScopeCore"/>。
    /// 度量按 scope 求和（passes 取最大、converged 取合取、基准回流取析取），使全量渲染与逐 scope 渲染产出同一物理结果。
    /// </summary>
    private int ProjectAllScopes()
    {
        var scopes = ScopesWithCandidates();

        if (scopes.Count == 0)
        {
            // 全量请求但无候选 scope：与「零产出投影」同口径落一条闸窗汇总（判据可复算：targets=0 ∧ splitters=0）。
            if (LogEmissionGate.ShouldEmit("fde:LayoutProjection_zero_yield|(all)", 60000))
                EmitProjectionSummary("(all)", call: 0, passes: 0, targetCount: 0, splitterCount: 0,
                    totalChanged: 0, changedLastPass: 0, converged: true, diag: false,
                    basisLeafCalibrations: BasisLeafCalibrations);

            LastProjectionStats = LayoutProjectionStats.Empty;
            _needsReflowAfterProjection = false;
            return 0;
        }

        int totalChanged = 0;
        int passes = 0;
        int targetCount = 0;
        int splitterCount = 0;
        int changedLastPass = 0;
        bool converged = true;
        bool needsReflow = false;

        foreach (var scope in scopes)
        {
            totalChanged += ProjectScopeCore(scope);

            var stats = LastProjectionStats;
            targetCount += stats.Targets;
            splitterCount += stats.Splitters;
            passes = Math.Max(passes, stats.Passes);
            changedLastPass = stats.ChangedLastPass;
            converged &= stats.Converged;
            needsReflow |= _needsReflowAfterProjection;
        }

        LastProjectionStats = new LayoutProjectionStats(passes, targetCount, splitterCount, totalChanged, changedLastPass, converged);
        _needsReflowAfterProjection = needsReflow;
        return totalChanged;
    }

    /// <summary>有候选实体的 scope 全集（自候选索引反推，不另建一份 scope 注册表）。</summary>
    private List<string> ScopesWithCandidates()
    {
        var scopes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entity in _index.AllCandidates)
        {
            if (!_entityManager.TryGetComponent<ScopeComponent>(entity, out var scopeComponent))
                continue;
            if (string.IsNullOrWhiteSpace(scopeComponent.Scope))
                continue;

            if (seen.Add(scopeComponent.Scope))
                scopes.Add(scopeComponent.Scope);
        }

        return scopes;
    }

    /// <summary>
    /// 投影汇总的唯一发射口（首条 / 有产出 / 零产出闸窗三条路径共用同一字段集与同一模板）。
    /// </summary>
    private static void EmitProjectionSummary(
        string scope, int call, int passes, int targetCount, int splitterCount,
        int totalChanged, int changedLastPass, bool converged, bool diag,
        long basisLeafCalibrations)
    {
        FrontEndDrivenLog.Log("LayoutProjection_summary", new
        {
            scope,
            call,
            passes,
            targets = targetCount,
            splitters = splitterCount,
            totalChanged,
            changedLastPass,
            converged,
            diag,
            basisLeafCalibrations,
        });
    }

    private int ProjectScopeCore(string scope)
    {
        _needsReflowAfterProjection = false;

        // scope root 基准物理读回：root 控件不经实体→控件映射（Dock=Fill / 原生布局在投影之外改尺寸），
        // 逐控件判据看不到它；这里按同名口径把「root 基准 vs 物理 root」纳入同一投影判据。
        CalibrateScopeRootBasis(scope);

        _projectionDepth++;
        try
        {
            // 成员+深度排序每 scope 只算一次：收敛循环内成员/物理深度不随投影变化 → 不再「每遍 2 次全局 ToList + 重复排序」。
            var targets = BuildProjectionTargets(scope);
            var splitters = _index.SplittersInScope(scope);

            int totalChanged = 0;
            int passes = 0;
            int changedLastPass = 0;
            bool converged = false;

            // 诊断窗口按「投影调用」计（call），与「本次调用内的趟号」（pass）分离：
            // 旧实现把累计调用号当趟号输出，同一 scope 第 2 次投影起 pass 从 3 开始且被窗口截断 → 取证静默。
            int call = RegisterDiagCall(scope);
            bool diag = call <= 2;

            // 逐控件诊断行预算：一次投影调用一份；判定取证与首显取证共用（不再各持一个 40）。
            bool trace = diag && PerfTrace.DecisionTraceEnabled;
            _diagRowBudget = diag ? DiagnosticRowBudgetPerCall : 0;

            // 逐控件耗时按类型聚合：诊断窗口（diag=call<=2）判定前移到分配之前——关闭态零开销。
            // 旧实现只判全局开关：窗口外仍逐控件取时间戳、写类型字典，随后在 Emit 处整份丢弃。
            var typeTiming = diag && PerfTrace.TimingEnabled ? new TypeTimingAccumulator() : null;

            // 收敛判据：本趟零产出即收敛；到上限仍有产出 = 未收敛（显式上报，不留给下一次投影）。
            for (; passes < LayoutConvergencePolicy.MaxProjectionPasses; passes++)
            {
                changedLastPass = ProjectScopeOnce(scope, call, passes + 1, trace, typeTiming, targets, splitters);
                totalChanged += changedLastPass;
                if (changedLastPass == 0)
                {
                    passes++;
                    converged = true;
                    break;
                }
            }

            // M3 数据面：把本 scope 的目标几何发布给帧内核（Kernel 不自算，只用于 Plan/Apply）。
            PublishGeometryTargets(targets, scope);

            LastProjectionStats = new LayoutProjectionStats(
                passes, targets.Count, splitters.Count, totalChanged, changedLastPass, converged);

            // 取证聚合（单一事实来源）：一次投影只落一条汇总，替代「逐控件 × 逐 pass」的明细刷屏。
            // 判据可复算：passes/targets/totalChanged/changedLastPass 即 LastProjectionStats 原值。
            // R2：零产出投影（call>1）曾被整条跳过——既不计数、也没有可读条数，「声明了重绘但没画」无法判定。
            // 现按 scope 60s 闸窗汇总一条（与 Layout_Pending_Unsettled 同口径），判据可复算：totalChanged=0 ∧ converged ∧ call>1；
            // 窗口内被抑制的次数由闸本身承担，不再另存计数（避免第二表示）。
            bool zeroYield = converged && totalChanged == 0 && call > 1;
            if (!zeroYield || LogEmissionGate.ShouldEmit($"fde:LayoutProjection_zero_yield|{scope}", 60000))
            {
                EmitProjectionSummary(scope, call, passes, targets.Count, splitters.Count, totalChanged, changedLastPass, converged, diag, BasisLeafCalibrations);
            }

            if (!converged && LogEmissionGate.ShouldEmit($"fde:LayoutConvergenceProjection_violated|{scope}", 5000))
            {
                FrontEndDrivenLog.Log("LayoutConvergenceProjection_violated", new
                {
                    scope,
                    passes = passes,
                    maxPasses = LayoutConvergencePolicy.MaxProjectionPasses,
                    targets = targets.Count,
                    changedLastPass,
                    totalChanged,
                });
            }

            // 按控件类型聚合的耗时（一次投影每种类型一行；仅前两次调用窗口，量有界）：
            // stage=project 覆盖「判定 + ApplyBounds + splitter distance 写入」，用于回答控件类型分布，
            // 不再用逐控件判定行（那是决策取证，不是计时器）反推创建成本。
            if (typeTiming != null)
                typeTiming.Emit(scope, call, "project");

            return totalChanged;
        }
        finally
        {
            _projectionDepth--;
        }
    }

    /// <summary>
    /// 投影目标集的唯一口径：比例布局实体 ∨ 定点布局实体（与历史投影集逐值一致）；
    /// 原生接管实体跳过；按物理深度升序（父先子后）只排一次。
    /// </summary>
    private List<Entity> BuildProjectionTargets(string scope)
    {
        var targets = new List<Entity>();
        foreach (var entity in _index.CandidatesInScope(scope))
        {
            if (LayoutQuery.IsNativeIntent(_entityManager, entity))
                continue;

            bool proportional = _entityManager.HasComponent<ProportionalLayoutComponent>(entity);
            if (!proportional && !LayoutQuery.IsFixedPixels(_entityManager, entity))
                continue;

            if (!_entityManager.HasComponent<ComputedLayoutComponent>(entity))
                continue;

            targets.Add(entity);
        }

        targets.Sort((a, b) => LayoutQuery.PhysicalDepth(GetControl(a)).CompareTo(LayoutQuery.PhysicalDepth(GetControl(b))));
        return targets;
    }

    /// <summary>
    /// 目标几何发布（M3 数据面）：只读 ECS 目标 + 控件引用，构造 <c>Control → UiRect</c> 交给帧内核。
    /// <para>不写控件、不改变投影结果；没有这条发布，Kernel 的 Plan 只能退化为快照差异。</para>
    /// </summary>
    private void PublishGeometryTargets(IReadOnlyList<Entity> entities, string scope)
    {
        if (entities.Count == 0)
            return;

        var map = new Dictionary<Control, FrontEndDriven.Kernel.UiRect>(
            entities.Count, ReferenceEqualityComparer.Instance);

        foreach (var entity in entities)
        {
            var control = GetControl(entity);
            if (control == null || control.IsDisposed)
                continue;

            if (!_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var cl))
                continue;

            var (originX, originY) = ResolveParentOrigin(entity);
            map[control] = new FrontEndDriven.Kernel.UiRect(
                cl.Left - originX, cl.Top - originY, cl.Width, cl.Height);
        }

        FrontEndDriven.Kernel.UiKernelEntry.SetTargets(map);

        // M3 写面切换：Kernel 成为唯一 Bounds 写者（仅当 ApplyInProjection=true）。
        if (!FrontEndDriven.Kernel.UiKernelEntry.ApplyInProjection)
            return;

        Control? root = null;
        foreach (var control in map.Keys)
        {
            root = control.TopLevelControl;
            break;
        }

        if (root != null)
            FrontEndDriven.Kernel.UiKernelEntry.ApplyNow(root, scope);
    }

    private int ProjectScopeOnce(
        string scope, int call, int pass, bool trace, TypeTimingAccumulator? typeTiming,
        IReadOnlyList<Entity> proportional, IReadOnlyList<Entity> splitters)
    {
        int changed = 0;

        foreach (var entity in proportional)
        {
            var control = GetControl(entity);
            if (control == null || control.IsDisposed)
                continue;

            // 计时样本 = 本控件的整段投影（判据 + 可选基准回流 + ApplyBounds）；关闭态 Measure 返回空作用域。
            // 起点只取一次：类型累加与判定取证的 ms 共用同一时间戳（旧实现各取一次，同一控件两个起点）。
            var controlType = typeTiming != null ? control.GetType().Name : null;
            long itemStarted = typeTiming != null || trace ? PerfTrace.Timestamp() : 0;
            using var itemTiming = PerfTrace.Measure(controlType, typeTiming, itemStarted);

            if (!_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var cl))
                continue;

            // R1·纯 ECS 坐标换算：父相对 = cl(E) - cl(ECS父)。父原点取自 ECS 父实体 ComputedLayout
            //（SplitterPanel 实体自带 ComputedLayout，天然覆盖 splitter 面板语义；根实体父 = 宿主，原点 = root 的 HostBasisComponent.Left/Top）。
            // 不再读物理父链 → 投影结果由 ECS 唯一决定，确定性/幂等，首遍即正确（不依赖物理收敛）。
            var (originX, originY) = ResolveParentOrigin(entity);
            int relX = cl.Left - originX;
            int relY = cl.Top - originY;

            // 唯一判据（ProjectionGuard）：ECS 版本（目标 + 已投影标记）与物理 Bounds 快照共同参与。
            // ① 一致 → 跳过；② ECS 变了 → 重投影；③ ECS 没变但物理尺寸脱钩 → 先基准回流再投影（可数、可记录）。
            bool hasMarker = _entityManager.TryGetComponent<ProjectedLayoutComponent>(entity, out var marker);
            var markerStamp = hasMarker ? ProjectionStampAdapter.From(marker) : default;
            var physicalStamp = ProjectionStampAdapter.From(control);
            var verdict = EvaluateVerdict(hasMarker, cl, relX, relY, markerStamp, physicalStamp);

            if (verdict.RequiresBasisCalibration)
            {
                // M3 前置③：切换写面后不得以 physical 反推 ECS（否则把目标尺寸校准回旧物理值）。
                if (!FrontEndDriven.Kernel.UiKernelEntry.ApplyInProjection
                    && _basisFeedback.TryCalibrate(entity, ProjectionStampAdapter.From(cl, relX, relY), markerStamp, physicalStamp, out var calibration))
                {
                    BasisDecoupledCount++;
                    _needsReflowAfterProjection = true;
                    LogBasisDecoupled(scope, control, in calibration);

                    // 回流只改尺寸：以校准后的 ECS 几何重算目标，位置仍由 ECS 决定。
                    if (_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var refreshed))
                    {
                        cl = refreshed;
                        (originX, originY) = ResolveParentOrigin(entity);
                        relX = cl.Left - originX;
                        relY = cl.Top - originY;
                    }

                    // 判据换用新物理快照重判，取证行必须与判据同源：
                    // 旧实现就地重判却仍把校准前的 physicalStamp 写进取证行（physical 与 decision 不同源）。
                    physicalStamp = ProjectionStampAdapter.From(control);
                    verdict = EvaluateVerdict(hasMarker, cl, relX, relY, markerStamp, physicalStamp);
                }
            }

            if (!verdict.RequiresProjection)
            {
                if (trace)
                {
                    EmitDecisionTrace(scope, call, pass, control, controlType, skipped: true, hasMarker, markerStamp, itemStarted);
                }
                else
                {
                    EmitFirstShowProjectRow(scope, call, pass, entity, control, cl, relX, relY, originX, originY,
                        hasMarker, markerStamp, physicalStamp, verdict.Decision, skipped: true);
                }
                continue;
            }

            if (trace)
            {
                EmitDecisionTrace(scope, call, pass, control, controlType, skipped: false, hasMarker, markerStamp, itemStarted);
            }
            else
            {
                // 发射条件与 skipped 分支完全对称（旧实现此处额外要求 pass == 1，令「同一次投影的两趟」与「两轮 Reflow」不可区分）。
                EmitFirstShowProjectRow(scope, call, pass, entity, control, cl, relX, relY, originX, originY,
                    hasMarker, markerStamp, physicalStamp, verdict.Decision, skipped: false);
            }

            // Bounds 写入只经 PropertyApplier 内核（单一权威）：控件能力适配（如 TextBoxBase.AutoSize=false）
            // 与像素属性路径共用，杜绝「比例投影绕过适配 → 声明高度被原生回缩」。
            // M3 写面切换：ApplyInProjection=true 时跳过此处，由 UiKernelEntry.ApplyNow 成为唯一写者。
            if (!FrontEndDriven.Kernel.UiKernelEntry.ApplyInProjection)
                PropertyApplier.ApplyBounds(control, relX, relY, cl.Width, cl.Height, _adapter);
            MarkProjected(entity, relX, relY, cl.Width, cl.Height, cl.Generation);
            changed++;
        }

        // 分割容器：尺寸变化时按 SplitterRatio 重算 SplitterDistance（物理基线差异，容差 1px）。
        // 成员来自索引的 scope 分组（不再每次投影全局枚举 SplitterRatioComponent）。
        foreach (var entity in splitters)
        {
            if (!_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var cl))
                continue;

            var control = GetControl(entity);
            if (control is not SplitContainer sc || sc.IsDisposed)
                continue;

            // 分割容器同属「投影目标」，按类型聚合时单列（其成本含 SplitterDistance 结算）。
            var splitterType = typeTiming != null ? sc.GetType().Name : null;
            using var splitterTiming = PerfTrace.Measure(splitterType, typeTiming);

            // 防御并发：枚举到 splitter 组件后可能已被并发销毁移除，Try 读避免抛异常。
            if (!_entityManager.TryGetComponent<SplitterRatioComponent>(entity, out var ratio))
                continue;

            // E1·分割基准按方向选取（SplitterMath 单一权威）：Vertical 沿宽、Horizontal 沿高，
            // 方向回退同样经 SplitterMath.ResolveOrientation（物理方向优先、配置声明兜底），与 Ports.CalculateSplitterDistance 同源，
            // 消除 Math.Max 对「比高还宽的横向分割/比宽还高的纵向分割」取错基准维度的缺陷。
            // E-12：distance=0 是合法极端值（比例 0），不得短路跳过；仅容器尺寸无效（≤0）时跳过，避免 Set 抛越界。
            int dimension = sc.Orientation == Orientation.Vertical ? cl.Width : cl.Height;
            if (dimension <= 0)
                continue;

            // 物理容器尺寸必须先收敛到 ECS：distance 由 ECS 尺寸算出，若落在仍是旧宽度（启动/二次 Resize 瞬态）
            // 的物理控件上，SplitterMoved 会按 distance/旧物理宽 回写比例，把 0.75/0.60 固化成一堆失真值。
            // 此处按 ECS 回投影一次，确保「distance 的计算基准 == 物理承载宽度」。
            // 判据与比例目标完全同源（ProjectionGuard）：分割容器同样可能「ECS 自洽但物理尺寸脱钩」。
            int physicalWidth = _adapter.GetWidth(sc);
            int physicalHeight = _adapter.GetHeight(sc);

            bool hasMarker = _entityManager.TryGetComponent<ProjectedLayoutComponent>(entity, out var marker);
            var markerStamp = hasMarker ? ProjectionStampAdapter.From(marker) : default;
            var physicalStamp = ProjectionStampAdapter.From(sc);
            var (originX, originY) = ResolveParentOrigin(entity);
            int relX = cl.Left - originX;
            int relY = cl.Top - originY;
            var verdict = EvaluateVerdict(hasMarker, cl, relX, relY, markerStamp, physicalStamp);

            if (verdict.RequiresBasisCalibration)
            {
                // M3 前置③：splitter 走同一守卫（切换后不以 physical 反推 ECS）。
                if (!FrontEndDriven.Kernel.UiKernelEntry.ApplyInProjection
                    && _basisFeedback.TryCalibrate(entity, ProjectionStampAdapter.From(cl, relX, relY), markerStamp, physicalStamp, out var calibration))
                {
                    BasisDecoupledCount++;
                    _needsReflowAfterProjection = true;
                    LogBasisDecoupled(scope, sc, in calibration);

                    if (_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var refreshed))
                    {
                        cl = refreshed;
                        (originX, originY) = ResolveParentOrigin(entity);
                        relX = cl.Left - originX;
                        relY = cl.Top - originY;
                    }

                    physicalWidth = _adapter.GetWidth(sc);
                    physicalHeight = _adapter.GetHeight(sc);
                    verdict = EvaluateVerdict(hasMarker, cl, relX, relY, markerStamp, ProjectionStampAdapter.From(sc));
                }
            }

            if (verdict.RequiresProjection)
            {
                PropertyApplier.ApplyBounds(sc, relX, relY, cl.Width, cl.Height, _adapter);
                MarkProjected(entity, relX, relY, cl.Width, cl.Height, cl.Generation);
                changed++;
            }

            // E2-1·夹取前置（SplitterMath 单一夹取点）：SplitterDistance 的物理可表达域是
            // [Panel1MinSize, dimension − Panel2MinSize − SplitterWidth]，与比例域 [0,1] 不等；
            // 声明比例落在边界带时按原始值写入会被平台钳制，读回差恒 >1 ⇒ 每趟 changed++ ⇒ 跑满 MaxProjectionPasses。
            // 故以夹取后的值同时作为写入值与比较目标（适配器不得再夹一次：WinFormsControlAdapter.SetSplitterDistance 直写）。
            var resolved = SplitterMath.ResolveDistance(
                ratio.Ratio, sc.Orientation, cl.Width, cl.Height,
                sc.Panel1MinSize, sc.Panel2MinSize, sc.SplitterWidth);
            int distance = resolved.Value;
            if (resolved.Clamped)
                ClampedSplitterCount++;

            int physicalDistance = _adapter.GetSplitterDistance(sc);
            if (_diagRowBudget > 0)
            {
                // 首显回归取证 D5（一次性，Info 级）：分割条距离用什么基准结算，物理宽与 ECS 宽是否已收敛。
                // 行预算与逐控件取共用同一个（旧实现另有局部 diagBudget，同一函数两套上限）。
                var splitterKey = $"fde:LayoutFirstShow_splitter|{scope}|{DisplayName(sc)}";
                if (LogEmissionGate.ShouldEmit(splitterKey, 60000))
                {
                    _diagRowBudget--;
                    FrontEndDrivenLog.Log("LayoutFirstShow_splitter", new
                    {
                        scope,
                        control = DisplayName(sc),
                        ratio = ratio.Ratio,
                        ecsWidth = cl.Width,
                        physicalWidth,
                        distance,
                        physicalDistance,
                    });
                }
            }
            if (Math.Abs(physicalDistance - distance) <= 1)
                continue;

            _adapter.SetSplitterDistance(sc, distance);
            changed++;
        }

        return changed;
    }

    private Control? GetControl(Entity entity) => _controlPool.GetControl(entity) as Control;

    /// <summary>
    /// scope root 基准的物理读回与回流：root 控件只按 <c>root:{scope}</c> 名注册（无实体→控件映射），
    /// 因此逐控件投影看不到它；而 Dock=Fill / 原生布局会在投影之外把 root 撑到宿主尺寸。
    /// 若不在这里比对「HostBasisComponent（ECS 基准）vs root 控件物理尺寸」，基准会停在旧数，
    /// 逐控件判据对全子树都回答「已投影」→ 永久冻结。判据仍走 <see cref="ProjectionGuard"/>，写回走回流通道。
    /// </summary>
    private void CalibrateScopeRootBasis(string scope)
    {
        Control? rootControl;
        try
        {
            rootControl = _controlPool.GetControl($"root:{scope}");
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (rootControl == null || rootControl.IsDisposed || !rootControl.IsHandleCreated)
            return;

        Entity root = default;
        bool found = false;
        var candidates = _index.CandidatesInScope(scope);
        for (int i = 0; i < candidates.Count; i++)
        {
            var entity = candidates[i];
            if (!_entityManager.TryGetComponent<HostBasisComponent>(entity, out var basis) || !basis.IsValid)
                continue;
            if (_entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parent) && parent.ParentEntity.IsValid)
                continue;

            root = entity;
            found = true;
            break;
        }

        if (!found)
            return;

        if (!_entityManager.TryGetComponent<HostBasisComponent>(root, out var rootBasis) || !rootBasis.IsValid)
            return;

        // 基准真源与 HostBasisSystem 同口径：宿主客户区（宿主 0×0 时回退父面板客户区）。root 控件挂在宿主上，
        // 故 Parent 即宿主；root==宿主（同名残留）时直接取自身。只取尺寸，原点仍由 ECS 基准决定。
        var host = rootControl.Parent ?? rootControl;
        int hostWidth = host.ClientSize.Width;
        int hostHeight = host.ClientSize.Height;
        if ((hostWidth <= 0 || hostHeight <= 0) && host.Parent != null)
        {
            hostWidth = host.Parent.ClientSize.Width;
            hostHeight = host.Parent.ClientSize.Height;
        }

        if (hostWidth <= 0 || hostHeight <= 0)
            return;

        var ecsStamp = new ProjectionStamp(rootBasis.Left, rootBasis.Top, rootBasis.Width, rootBasis.Height);
        var physical = new ProjectionStamp(0, 0, hostWidth, hostHeight);

        // root 的「已投影标记」就是基准本身（root 控件不经 ProjectScope 写入）：只有物理尺寸不同才是脱钩。
        var verdict = ProjectionGuard.Evaluate(true, ecsStamp, ecsStamp, physical);
        if (!verdict.RequiresBasisCalibration)
            return;

        if (!_basisFeedback.TryCalibrate(root, ecsStamp, ecsStamp, physical, out var calibration))
            return;

        BasisDecoupledCount++;
        _needsReflowAfterProjection = true;
        LogBasisDecoupled(scope, rootControl, in calibration);
    }

    /// <summary>
    /// 投影入口唯一判据：把 ECS 目标、已投影标记、物理结果三方交给 <see cref="ProjectionGuard"/>。
    /// 所有投影入口（比例目标 / 分割容器 / 后续新增入口）必须经此方法，禁止各自写一份比较。
    /// </summary>
    private static ProjectionVerdict EvaluateVerdict(
        bool hasMarker, in ComputedLayoutComponent layout, int relX, int relY,
        in ProjectionStamp marker, in ProjectionStamp physical)
        => ProjectionGuard.Evaluate(hasMarker, ProjectionStampAdapter.From(layout, relX, relY), marker, physical);

    /// <summary>
    /// 逐控件判定四字段单源取证（默认开，<c>FILEDRIVEN_PERF_TRACE=0</c> 关闭）。
    /// <para>同一控件只从这里发射，字段 <c>call/pass/skipped/marker</c> 即判读口径：</para>
    /// <list type="bullet">
    /// <item>call 相同、pass 1→2、skipped false→true ⇒ 同一次投影内的两趟（布局算 1 次，投影遍历 2 趟）。</item>
    /// <item>call 1→2、pass 相同、skipped 均 true ⇒ 两轮 Reflow 的零产出投影（第二趟不写 Bounds）。</item>
    /// <item>四字段完全相同且 duplicate=true ⇒ 纯重复打印（同一状态被发射两次，不是第二次布局）。</item>
    /// </list>
    /// <para>有界：仅前两次投影调用窗口内发射；每次调用最多 <see cref="DiagnosticRowBudgetPerCall"/> 行
    /// （与首显取证共用同一预算）；重复比对表达 <see cref="DecisionStampCapacity"/> 后整表清空
    /// （只丢比对起点，不丢本行事实）。</para>
    /// </summary>
    private void EmitDecisionTrace(
        string scope, int call, int pass, Control control, string? controlType,
        bool skipped, bool hasMarker, ProjectionStamp markerStamp, long itemStartedTicks)
    {
        if (_decisionStamps == null || _diagRowBudget <= 0)
            return;

        var name = DisplayName(control);
        var marker = hasMarker ? markerStamp.ToString() : "<none>";
        var key = scope + "|" + name;
        var stamp = new DecisionStamp(call, pass, skipped, marker);

        bool duplicate = _decisionStamps.TryGetValue(key, out var last) && last.Equals(stamp);
        if (_decisionStamps.Count >= DecisionStampCapacity && !_decisionStamps.ContainsKey(key))
            _decisionStamps.Clear();

        _decisionStamps[key] = stamp;
        _diagRowBudget--;

        FrontEndDrivenLog.Log("LayoutProjection_decision_trace", new
        {
            scope,
            call,
            pass,
            control = name,
            type = controlType ?? control.GetType().Name,
            skipped,
            marker,
            duplicate,
            ms = Math.Round(PerfTrace.ElapsedMs(itemStartedTicks), 1),
        });
    }

    /// <summary>
    /// 逐控件首显取证（**skipped / changed 唯一发射点**）：两分支原先各自维护一份逐字相同的匿名对象
    /// （ecs/rel/marker/physical/decision/*Basis 绑定各写一遍），且 changed 分支额外要求 <c>pass == 1</c>——
    /// 同一事实两条实现，条件不对称使「同一次投影的两趟」与「两轮 Reflow」在日志上不可区分。
    /// <para>预算：与判定取证共用 <see cref="_diagRowBudget"/>（一次投影调用一份，发一行扣一行）；
    /// 旧实现在检查处递减（被 60s 闸窗挡掉也扣额度），此处改为只在真正发射时扣。</para>
    /// </summary>
    private void EmitFirstShowProjectRow(
        string scope, int call, int pass, Entity entity, Control control,
        in ComputedLayoutComponent cl, int relX, int relY, int originX, int originY,
        bool hasMarker, in ProjectionStamp markerStamp, in ProjectionStamp physicalStamp,
        ProjectionDecision decision, bool skipped)
    {
        if (_diagRowBudget <= 0)
            return;

        var name = DisplayName(control);
        var key = $"fde:LayoutFirstShow_project|{scope}|{name}|" + (skipped ? "skipped" : "changed");
        if (!LogEmissionGate.ShouldEmit(key, 60000))
            return;

        _diagRowBudget--;
        FrontEndDrivenLog.Log("LayoutFirstShow_project", new
        {
            scope,
            call,
            pass,
            control = name,
            ecs = $"{cl.Left},{cl.Top},{cl.Width},{cl.Height}",
            rel = $"{relX},{relY},{cl.Width},{cl.Height}",
            marker = hasMarker ? markerStamp.ToString() : "<none>",
            skipped,
            physical = physicalStamp.ToString(),
            decision = decision.ToString(),
            relBasis = $"ecsParentOrigin={originX},{originY}",
            ecsBasis = $"dpi={(_entityManager.TryGetComponent<LayoutBasisStampComponent>(entity, out var basis) ? basis.DeviceDpi : 0)}",
            physicalBasis = $"dpi={control.DeviceDpi},parentClient={control.Parent?.ClientSize.Width}x{control.Parent?.ClientSize.Height}",
        });
    }

    /// <summary>判定四字段元组（call/pass/skipped/marker）：用于识别「同一状态被重复发射」。</summary>
    private readonly record struct DecisionStamp(int Call, int Pass, bool Skipped, string Marker);

    /// <summary>
    /// 基准校准记录（同一签名只落一条）：ECS 不变而物理尺寸不符，校准动作必须可数可查。
    /// <para>叶控件（ComboBox/DateTimePicker/UpDownBase 原生固定高度回流）是<b>设计行为</b>，
    /// 降为 Debug，避免每次启动固定 9 条 Warning 淹没真正的异常校准；host/container 仍是 Warning。
    /// 一次校准只落这一行（原 LayoutProjection_basis_reflow 已并入，不再由通道侧二次发射）。</para>
    /// </summary>
    private void LogBasisDecoupled(string scope, Control control, in BasisCalibration calibration)
    {
        var isLeaf = calibration.Target == BasisFeedbackChannel.LeafTarget;
        if (isLeaf) BasisLeafCalibrations++;
        var msgId = isLeaf ? "LayoutProjection_basis_reflow_leaf" : "LayoutProjection_basis_decoupled";
        var key = $"fde:{msgId}|{scope}|{DisplayName(control)}";
        if (!LogEmissionGate.ShouldEmit(key, 60000))
            return;

        FrontEndDrivenLog.Log(msgId, new
        {
            scope,
            control = DisplayName(control),
            target = calibration.Target,
            ecs = calibration.Ecs.ToString(),
            projected = calibration.Projected.ToString(),
            physical = calibration.Physical.ToString(),
            decoupled = BasisDecoupledCount,
            calibrated = _basisFeedback.CalibrationCount,
        });
    }

    /// <summary>Pillar A·写入投影标记（SetBounds 后记录本次投影的 ECS bounds 与结算代次）。</summary>
    private void MarkProjected(Entity entity, int left, int top, int width, int height, long generation)
        => _entityManager.AddOrSetComponent(entity, new ProjectedLayoutComponent
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height,
            Generation = generation
        });

    /// <summary>
    /// R1·纯 ECS 父原点：实体物理父的全局 form 原点，取自 ECS 而非物理树
    /// （单一权威见 <see cref="EcsParentOrigin.Resolve"/>）。与物理父链无关 → 挂载时序不影响坐标正确性。
    /// </summary>
    private (int X, int Y) ResolveParentOrigin(Entity entity)
    {
        var origin = EcsParentOrigin.Resolve(_entityManager, entity);
        return (origin.X, origin.Y);
    }
}
