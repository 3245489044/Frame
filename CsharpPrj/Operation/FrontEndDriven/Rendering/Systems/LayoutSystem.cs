#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Common.Diagnostics;
using ECS.Bridge;
using ECS.Core;
using FrameworkAbstractions.ComponentRegistry;
using TConfig.ECS.Components;
using FrontEndDriven.ECS.Components;
using FrontEndDriven;
using FrontEndDriven.ControlRender.Diagnostics;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.Diagnostics;
using FrameworkAbstractions.ComponentRegistry;
using ECS.Components;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Scheduling;
using Modules.Frameworks.LayoutKernel.Solving;
// G5 裁决对象（LayoutVerdict）与布局系统不同命名空间：缺此 using 时 CS0103（fc-b6 遗留）。
using FrontEndDriven.Rendering.Systems;

namespace FrontEndDriven.ECS.Systems;

/// <summary>布局重算入口来源（「唯一入口=LayoutSubsystem」契约的可观测证据）。</summary>
internal enum LayoutEntrySource
{
    /// <summary>内容管线 / 单测直调（非几何反应式入口）。</summary>
    Legacy,

    /// <summary>内容管线（RenderPipelineStages → LayoutSystem.Update）；结构变更后的显式重算，非几何脏块路径。</summary>
    ContentPipeline,

    /// <summary>几何反应式入口 LayoutSubsystem.Reflow。</summary>
    GeometrySubsystem
}

public class LayoutSystem
{
    private readonly EntityManager _entityManager;

    /// <summary>基准解析（父容器可达成显示区 / root 自身基准 / 物理 DPI）；由本系统构造注入解析器与控件池。</summary>
    private readonly LayoutBasisReader _basis;

    /// <summary>候选/父子索引（脏块与投影成员唯一真源；结构稳定时零枚举）。</summary>
    private readonly LayoutCandidateIndex _candidates;

    /// <summary>脏块判定：算法本体在内核，本侧只提供 ECS 成员索引与输入映射（<see cref="LayoutEntityModel"/>）。</summary>
    private readonly LayoutDirtyTracker<Entity> _dirtyTracker;

    /// <summary>ECS → 内核模型端口（判脏与结算共用同一输入映射）。</summary>
    private readonly LayoutEntityModel _model;

    /// <summary>结算趟循环（无状态，复用实例避免每次重排分配）。</summary>
    private readonly LayoutPassRunner<Entity> _passRunner = new();

    /// <summary>布局结算代次（每次 RunPending 递增；ComputedLayout.Generation 的写入源）。</summary>
    private long _layoutEpoch;

    // 逐控件结算耗时按类型聚合（默认开；FILEDRIVEN_PERF_TIMING=0 关闭）。关闭态为 null：不取时间戳、不构造类型名。
    private readonly TypeTimingAccumulator? _computeTiming = PerfTrace.TimingEnabled ? new TypeTimingAccumulator() : null;

    /// <summary>每个 scope 的结算计时发射窗口（前两次；使运行期反复重排不会无界增行）。</summary>
    private readonly Dictionary<string, int> _computeTimingRuns = new(StringComparer.OrdinalIgnoreCase);
    private const int ComputeTimingRunsPerScope = 2;

    /// <summary>待后置上报的收敛工作集（按 scope；由 FlushConvergenceReport 消费一次）。</summary>
    private readonly Dictionary<string, PendingReport> _pendingConvergenceReports =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>「报告滞后于投影」的时序闸门：未投影的 scope 只延后，不产出违规结论。</summary>
    private readonly LayoutKernel.Runtime.ProjectionCompletionGate _projectionGate = new();

    /// <summary>延后提示的去重锚（同 scope 同代次只落一条 Debug）。</summary>
    private long _lastDeferredEpoch = -1;
    private string? _lastDeferredScope;

    /// <summary>本趟「分配记录与当前父矩形不符」的聚合计数（每次 RunPending 归零）。</summary>
    private int _allocationNotAdopted;

    /// <summary>同上取样（前 5 个实体，用于一条日志内复算）。</summary>
    private readonly List<string> _allocationNotAdoptedSample = new(5);

    /// <summary>待上报的收敛工作集 + 产生它的重算代次（代次用于与投影完成度对齐）。</summary>
    private readonly record struct PendingReport(IReadOnlyList<Entity>? Entities, long Epoch);

    /// <summary>一次顶层重算的实际待算成员与需要参与分配/基准解析的父实体集合。</summary>
    private readonly record struct PendingWorkSet(HashSet<Entity> Pending, HashSet<Entity> Parents);

    /// <summary>
    /// 后置上报收敛结论（唯一上报点：Recalculate → Project 全部结束后调用一次）。
    /// 投影前实体尚无 ComputedLayout，若在重算内部就地上报，必然显示 missing=全部。
    /// <para>时序闸门：该 scope 的投影代次未追平本报告的重算代次时<b>只延后</b>（Debug），
    /// 绝不产出违规结论——否则启动期必刷一条恒红 WARNING（2026-11-12 日志 19/37 行实证）。</para>
    /// </summary>
    internal void FlushConvergenceReport(string scope)
    {
        if (!_pendingConvergenceReports.TryGetValue(scope, out var pending))
            return;

        if (!_projectionGate.IsSatisfied(scope, pending.Epoch))
        {
            // 同一 scope 同一代次只提示一次：延后是常态（重算与投影本就分阶段），不该按帧刷屏。
            if (_lastDeferredEpoch != pending.Epoch || !string.Equals(_lastDeferredScope, scope, StringComparison.Ordinal))
            {
                _lastDeferredEpoch = pending.Epoch;
                _lastDeferredScope = scope;
                // 必须打印真实已投影代次：旧值恒 -1 时「闸门生效」与「闸门未接线」在日志上不可区分。
                var hasProjected = _projectionGate.TryGetProjectedEpoch(scope, out var projected);
                FrontEndDrivenLog.Log("LayoutConvergenceReport_deferred", new
                {
                    scope = string.IsNullOrEmpty(scope) ? "(all)" : scope,
                    reason = "projection-not-completed",
                    epoch = pending.Epoch,
                    projectedEpoch = hasProjected ? projected : -1,
                });
            }

            return;
        }

        _pendingConvergenceReports.Remove(scope);
        LayoutConvergenceReport.Report(_entityManager, scope, pending.Entities, emit: true);
    }

    /// <summary>
    /// 登记后置收敛报告：报告单元 = 「实体所属 scope」，不是「调用方 scope」。
    /// <para>全量入口（scope 为空）按实体 ScopeComponent 分区登记，使各 scope 只断言自己的实体、
    /// 且只在自己投影完成后出结论——跨 scope 混报会让 A 的投影替 B 的缺失背书，
    /// total 也会随装载顺序漂移（实测同一 scope 一次运行 11→16 两次）。</para>
    /// <para>无 ScopeComponent 的实体不在任何 scope 的投影目标集内
    /// （<c>LayoutProjector.BuildProjectionTargets</c> 按 scope 建集），不属于本报告的断言域。</para>
    /// </summary>
    private void RegisterPendingReports(string? scope, IReadOnlyList<Entity>? entities, long epoch)
    {
        if (!string.IsNullOrEmpty(scope) || entities == null)
        {
            _pendingConvergenceReports[scope ?? string.Empty] = new PendingReport(entities, epoch);
            return;
        }

        Dictionary<string, List<Entity>>? byScope = null;
        foreach (var entity in entities)
        {
            if (!_entityManager.TryGetComponent<ScopeComponent>(entity, out var scopeComp)
                || string.IsNullOrEmpty(scopeComp.Scope))
            {
                continue;
            }

            byScope ??= new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase);
            if (!byScope.TryGetValue(scopeComp.Scope, out var list))
                byScope[scopeComp.Scope] = list = new List<Entity>();
            list.Add(entity);
        }

        if (byScope == null)
            return;

        foreach (var (entityScope, list) in byScope)
            _pendingConvergenceReports[entityScope] = new PendingReport(list, epoch);
    }

    /// <summary>投影完成回调（唯一入口：投影端口 Project 成功后）。推进该 scope 的已投影代次。</summary>
    internal void MarkProjected(string scope)
    {
        _projectionGate.MarkProjected(scope, _layoutEpoch);
    }

    /// <summary>注入统一同步父容器可达成显示区解析器（TabControl 自动扣页签条+边框 inset）；测试态可传 null 走父 ContainerSize 单跳兜底。</summary>
    public LayoutSystem(EntityManager entityManager, ContainerBasisResolver? basisResolver, ControlPool? controlPool = null)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _basis = new LayoutBasisReader(_entityManager, basisResolver, controlPool);
        _candidates = new LayoutCandidateIndex(_entityManager);
        _model = new LayoutEntityModel(_entityManager, _candidates, _basis);
        _dirtyTracker = new LayoutDirtyTracker<Entity>(_model);
    }

    /// <summary>候选索引（同程序集投影器共享，避免重复全局枚举）。</summary>
    internal LayoutCandidateIndex CandidateIndex => _candidates;

    /// <summary>最近一次重算度量（诊断/取证）。</summary>
    internal LayoutWorkStats LastWorkStats { get; private set; } = LayoutWorkStats.Empty;

    /// <summary>全量待结算实体数（聚合账本 "(all)" 的真值；分 scope 结算后用于回写 layoutReady）。</summary>
    private int CountPendingAcrossCandidates()
    {
        var count = 0;
        foreach (var entity in _candidates.AllCandidates)
        {
            if (_entityManager.HasComponent<PendingLayoutComponent>(entity)) count++;
        }

        return count;
    }

    /// <summary>最近一次重算入口来源。</summary>
    internal LayoutEntrySource LastEntrySource { get; private set; } = LayoutEntrySource.Legacy;

    /// <summary>由 LayoutSubsystem 装配时置 true：几何重算必须来自子系统入口 + root 基准必须是物理宿主。</summary>
    internal bool EnforceGeometryContracts { get; set; }

    /// <summary>入口契约违规次数（非 0 = 有几何重算绕过 LayoutSubsystem）。</summary>
    internal int EntryContractViolations { get; private set; }

    /// <summary>基准契约违规次数（非 0 = root 使用了声明值兜底而非物理宿主）。</summary>
    internal int BasisContractViolations { get; private set; }

    /// <summary>DPI 契约违规次数（非 0 = 有 DIP→像素换算发生在设备 DPI 未知时）。</summary>
    internal int DpiContractViolations { get; private set; }

    /// <summary>内容管线入口：只消费显式 Pending（结构变更后的重算），不做几何脏块判定。</summary>
    public void Update()
    {
        RecordEntry(string.Empty, LayoutEntrySource.ContentPipeline);

        var candidates = _candidates.AllCandidates;
        var work = BuildPendingWorkSet(candidates, onlyExistingPending: true);
        if (work.Pending.Count == 0)
        {
            // 无待结算实体 = 全量已收敛：显式写回聚合入口，避免上一趟的 "(all)" 残余永久压低 layoutReady。
            FrontEndDriven.Kernel.UiKernelEntry.RecordLayoutVerdict(string.Empty, 0, 0, converged: true);
            return;
        }

        // 报告口径 = 本次工作集：不得让增量重算以「全进程实体」为分母（否则会替他 scope 的实体报违规）。
        // 本入口只重算、不投影：报告按实体自身 scope 分区登记，由各自 scope 的投影完成点触发上报。
        // 禁止在此补 FlushConvergenceReport(string.Empty)：空 scope 永远不会被任何投影追平，
        // 那会把「延后」变成「静默消失」（比误报更坏）；这是 R1 已封堵的旁路，改回即同一病灶复发。
        RunPending(string.Empty, work.Pending, work.Parents, candidates.Count, work.Pending.ToArray(), null);
    }

    /// <summary>脏块级重算（几何反应式唯一实现）：只置脏/清尺寸/重算/报告脏块内实体。</summary>
    internal void Update(LayoutDirtyBlock<Entity> block)
    {
        if (block.IsEmpty)
            return;

        var pending = new HashSet<Entity>();
        foreach (var entity in block.Entities)
        {
            if (_entityManager.HasComponent<PendingLayoutComponent>(entity))
                pending.Add(entity);
        }

        if (pending.Count == 0)
            return;

        // 上报统一由投影完成点触发（LayoutSubsystem 两轮 Recalculate → Project 之后），此处只登记。
        RunPending(block.Scope, pending, block.Parents, block.Entities.Count, block.Entities, block.InputHashes);
    }

    private void RunPending(
        string scope,
        HashSet<Entity> pending,
        HashSet<Entity> parents,
        int candidateCount,
        IReadOnlyList<Entity>? reportEntities,
        IReadOnlyDictionary<Entity, long>? knownInputHashes)
    {
        var basisBlocked = new HashSet<Entity>();
        var basisPending = new HashSet<Entity>();
        var epoch = ++_layoutEpoch;

        BeginSplitterClampRun();

        _allocationNotAdopted = 0;
        _allocationNotAdoptedSample.Clear();

        // 本次结算的逐类型耗时样本：发射窗口（每个 scope 前两次结算）在采样前判定——
        // 窗口外返回 null ⇒ 回调内不取时间戳、不写类型字典（旧实现窗口外照常计时后整份丢弃）。
        var computeTiming = BeginComputeTiming(scope);
        computeTiming?.Reset();

        // 结算总耗时（每块一个 Stopwatch）：与逐类型采样窗口无关，供事务事实账的 layoutMs 单源。
        var computeWatch = System.Diagnostics.Stopwatch.StartNew();

        // 结算趟循环（零产出即收敛 / 趟数上限单源）在内核；本侧只提供重算、单节点结算、旧基准补偿三个回调。
        var outcome = _passRunner.Run(
            pending,
            epoch,
            (pendingSet, generation) => ReconcileMinAllocations(parents, pendingSet, generation),
            (entity, generation) => ComputeOne(entity, knownInputHashes, generation, basisBlocked, basisPending, computeTiming),
            (pendingSet, resized) => RequeueChildrenWithStaleBasis(resized, pendingSet));

        // 按控件类型聚合的结算耗时（每种类型一行；仅每个 scope 前两次结算，量有界）。
        EmitComputeTiming(scope, computeTiming);

        // 事务事实账的 layoutMs：本块结算墙钟（唯一来源；不依赖逐类型采样窗口）。
        computeWatch.Stop();
        FrontEndDriven.Kernel.UiKernelEntry.RecordCompute(computeWatch.Elapsed.TotalMilliseconds);

        // 「基准未就绪（声明值兜底被契约拒绝 / 挂载前尚无物理宿主）」是排队事实，不是布局缺陷：
        // 不得计入 missing 触发违规。首显固定顺序为 Creation 先于挂载，此时 root 尚无可解析的物理宿主——
        // 旧实现只在声明兜底被拒时记 basisBlocked，挂载前返回 false 的实体落入 Unsettled 误报。
        var reportSet = reportEntities;
        if ((basisBlocked.Count > 0 || basisPending.Count > 0) && reportSet != null)
        {
            var filtered = new List<Entity>(reportSet.Count);
            foreach (var entity in reportSet)
            {
                if (!basisBlocked.Contains(entity) && !basisPending.Contains(entity))
                    filtered.Add(entity);
            }
            reportSet = filtered;
        }

        // 收敛报告后置：此处只取样（不落日志），由报告闸门在「该报告所属 scope 的投影完成后」统一上报。
        // 空 scope 的全量入口必须按实体自身 scope 分区——报告单元是 scope，不是调用：若以 "" 记账，
        // 该条目永远等不到同名投影（投影永远带具体 scope），报告退化为「永久延后 = 静默消失」。
        var report = LayoutConvergenceReport.Report(_entityManager, scope, reportSet, emit: false);
        RegisterPendingReports(scope, reportSet, _layoutEpoch);

        if (basisBlocked.Count > 0)
        {
            var names = new List<string>(basisBlocked.Count);
            foreach (var entity in basisBlocked)
                names.Add(ControlNameOf(entity));
            FrontEndDrivenLog.Log("LayoutConvergenceReport_basis_blocked", new
            {
                scope = string.IsNullOrEmpty(scope) ? "(all)" : scope,
                count = basisBlocked.Count,
                entities = string.Join(",", names),
            });
        }

        // 单一裁决（G5）：趟数 / 剩余 / 是否耗尽在一处判定；统计出口与日志出口只投影它，不各自再判。
        var verdict = LayoutVerdict.Of(
            outcome.Passes,
            outcome.RemainingPending,
            outcome.Converged,
            LayoutConvergencePolicy.MaxLayoutPasses);
        // 收敛结论只有一个生产者：写面结算即记账，日志面与只读面只投影（禁第二判据）。
        FrontEndDriven.Kernel.UiKernelEntry.RecordLayoutVerdict(
            scope, verdict.Passes, verdict.Remaining, verdict.Converged);
        if (!string.IsNullOrEmpty(scope))
        {
            // 分 scope 结算也要回写聚合账本：否则 "(all)" 只停在首拍，layoutReady 永久为 false。
            var globalRemaining = CountPendingAcrossCandidates();
            FrontEndDriven.Kernel.UiKernelEntry.RecordLayoutVerdict(
                string.Empty, verdict.Passes, globalRemaining, globalRemaining == 0);
        }

        LastWorkStats = new LayoutWorkStats(
            candidateCount,
            verdict.Passes,
            verdict.Converged,
            verdict.Remaining,
            outcome.ReconcileScans,
            outcome.ComputeAttempts,
            report.Total);

        // 分割面板内容最小宽校验：几何已在本趟收敛，按真几何 + 子树声明最小宽给出结论（组件 + 数值）。
        ValidateSplitterContentFit(scope, reportSet);

        // 分配未采用是本趟的显式事实（不是静默回退）：一条日志可复算「谁、旧父矩形 vs 本趟基准」。
        if (_allocationNotAdopted > 0)
        {
            if (LogEmissionGate.ShouldEmit($"fde:Layout_Allocation_NotAdopted|{scope}", 60000))
            {
                FrontEndDrivenLog.Log("Layout_Allocation_NotAdopted", new
                {
                    scope = string.IsNullOrEmpty(scope) ? "(all)" : scope,
                    count = _allocationNotAdopted,
                    sample = string.Join(" | ", _allocationNotAdoptedSample),
                });
            }

            _allocationNotAdopted = 0;
            _allocationNotAdoptedSample.Clear();
        }

        if (verdict.PassesExhausted)
        {
            FrontEndDrivenLog.Log("LayoutConvergenceCycle_violated", new
            {
                scope = string.IsNullOrEmpty(scope) ? "(all)" : scope,
                passes = verdict.Passes,
                maxPasses = LayoutConvergencePolicy.MaxLayoutPasses,
                remaining = verdict.Remaining,
                dirty = candidateCount,
            });
        }
        else if (verdict.Unsettled)
        {
            // 反复 Retry 而本趟零产出：保持 Pending 是如实表达（不写 0 尺寸假几何），但代价必须可观测，
            // 否则「父区长期不可解析」会变成无界静默堆积。契约拒绝已有 basis_blocked 单独记账，此处只报其余。
            var names = new List<string>(3);
            foreach (var entity in pending)
            {
                if (basisBlocked.Contains(entity) || basisPending.Contains(entity))
                    continue;

                names.Add(ControlNameOf(entity));
                if (names.Count == 3)
                    break;
            }

            if (names.Count > 0
                && LogEmissionGate.ShouldEmit($"fde:Layout_Pending_Unsettled|{scope}", 60000))
            {
                FrontEndDrivenLog.Log("Layout_Pending_Unsettled", new
                {
                    scope = string.IsNullOrEmpty(scope) ? "(all)" : scope,
                    remaining = verdict.Remaining,
                    passes = verdict.Passes,
                    entities = string.Join(",", names),
                });
            }
        }
    }

    /// <summary>单节点结算回调：结算成功时比对外框尺寸，供内核把「父先子后」错序的间接子重新入队。</summary>
    private LayoutComputeOutcome ComputeOne(
        Entity entity, IReadOnlyDictionary<Entity, long>? knownInputHashes, long epoch,
        HashSet<Entity> basisBlocked, HashSet<Entity> basisPending, TypeTimingAccumulator? computeTiming)
    {
        var layoutType = computeTiming != null ? ResolveLayoutType(entity) : null;
        using var itemTiming = PerfTrace.Measure(layoutType, computeTiming);

        _entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var sizeBefore);
        long? knownHash = knownInputHashes != null && knownInputHashes.TryGetValue(entity, out var h) ? h : null;

        if (!TryComputeEntityLayout(entity, knownHash, epoch, out var blockedByBasis, out var pendingBasis))
        {
            if (blockedByBasis)
            {
                basisBlocked.Add(entity);
                return LayoutComputeOutcome.Blocked;
            }

            if (pendingBasis)
            {
                basisPending.Add(entity);
                return LayoutComputeOutcome.Blocked;
            }

            return LayoutComputeOutcome.NotComputed;
        }

        bool sizeChanged = _entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var sizeAfter)
            && (sizeAfter.Width != sizeBefore.Width || sizeAfter.Height != sizeBefore.Height);
        return LayoutComputeOutcome.Succeeded(sizeChanged);
    }

    /// <summary>
    /// 趟内工作集补偿：同一趟里子先于父被消费时，子按旧父基准结算并出队，父随后写入新尺寸，
    /// 本趟便以「pending 已空」判定收敛 —— 子再也不会被重估（表现为嵌套分栏滞后一档）。
    /// 这里只对「本趟尺寸/原点确实变化」的父的**直接子**、且「基准戳记录的父基准 ≠ 当前实时父基准」
    /// 的实体重新入队：既不重算整棵子树，也不会把写入被拒（TabPage 等）的实体反复拉回队列。
    /// </summary>
    private void RequeueChildrenWithStaleBasis(IReadOnlyList<Entity> resizedParents, HashSet<Entity> pending)
    {
        foreach (var parent in resizedParents)
        {
            foreach (var child in _candidates.ChildrenOf(parent))
            {
                if (!_entityManager.TryGetComponent<LayoutBasisStampComponent>(child, out var stamp))
                    continue;

                if (!_basis.TryGetParentContainerSize(child,
                    out var parentLeft, out var parentTop, out var parentWidth, out var parentHeight, out _))
                    continue;

                if (stamp.ParentLeft == parentLeft && stamp.ParentTop == parentTop
                    && stamp.ParentWidth == parentWidth && stamp.ParentHeight == parentHeight)
                    continue;

                pending.Add(child);
            }
        }
    }

    private bool TryComputeEntityLayout(
        Entity entity, long? knownInputHash, long epoch, out bool blockedByBasis, out bool pendingBasis)
    {
        blockedByBasis = false;
        pendingBasis = false;
        if (!_basis.TryGetParentContainerSize(entity,
            out var parentLeft, out var parentTop, out var parentWidth, out var parentHeight,
            out var selfBasisSource))
        {
            // 挂载前 Creation 阶段 root 尚无物理宿主（或父尚不可解析）：属于「基准未就绪」排队事实，
            // 不是布局缺陷。生产装配下归入 pendingBasis，不触发 Layout_Pending_Unsettled 误报。
            pendingBasis = EnforceGeometryContracts;
            return false;
        }

        // 契约①：root 基准必须是物理宿主（HostBasisComponent）。声明值兜底只允许作为无宿主解析器的单测缝：
        // 生产几何入口一旦走到声明值，直接拒绝计算并保持 Pending（Blocked），绝不把配置值当几何真源。
        if (EnforceGeometryContracts
            && selfBasisSource == LayoutSelfBasisSource.DeclaredFallback)
        {
            BasisContractViolations++;
            blockedByBasis = true;
            FrontEndDrivenLog.Log("LayoutContract_basis_not_host", new
            {
                entity = ControlNameOf(entity),
                basis = $"{parentLeft},{parentTop},{parentWidth}x{parentHeight}",
                source = "declared",
            });
            return false;
        }

        var inputs = _model.BuildInputs(entity, parentLeft, parentTop, parentWidth, parentHeight);

        // P1·固定布局：DPI 读数与「未知 DPI 拒绝」出口留 FED（平台读点 + 契约日志），换算与矩形公式在内核。
        if (inputs.Constraints.IsFixedPixels)
        {
            if (parentWidth <= 0 || parentHeight <= 0)
            {
                pendingBasis = EnforceGeometryContracts;
                return false;
            }

            int dpi = _basis.ResolveDpi(node: entity);
            if (dpi <= 0 && !ResolveUnknownLayoutDpi(entity, ref dpi, ref blockedByBasis))
                return false;

            inputs = inputs with { DeviceDpi = dpi };
        }

        // 比例 DIP/文本/Stack 依赖的有效 DPI 已由 BuildInputs 按声明解析；
        // 未知保持 0（内核不折算），由带句柄的下一趟补齐，不用 96 冒充真实设备 DPI。

        // 分割面板不入内核单节点分支：方向/栏宽物理真源在 SplitterLayoutSolver（只读宿主）。
        if (IsSplitterPanelEntity(entity))
        {
            if (!SplitterLayoutSolver.TryCompute(_entityManager, entity, parentLeft, parentTop, parentWidth, parentHeight, out var splitterComputed))
                return false;

            splitterComputed.Generation = epoch;
            LayoutComponentWriter.WriteComputed(_entityManager, entity, splitterComputed);
            WriteBasisStamp(entity, parentLeft, parentTop, parentWidth, parentHeight,
                deviceDpi: _basis.ResolveDpi(node: entity), knownInputHash: knownInputHash);
            AddOrSetContainerSize(entity, splitterComputed.Left, splitterComputed.Top, splitterComputed.Width, splitterComputed.Height);
            _entityManager.RemoveComponent<PendingLayoutComponent>(entity);
            MarkLayoutApplied(entity);
            return true;
        }

        // 单节点矩形结算（比例 / 固定像素 / dock=Fill）：公式与分支顺序的唯一实现在内核 LayoutSolver。
        bool hasAllocation = _entityManager.TryGetComponent<LayoutAllocationComponent>(entity, out var allocation);

        // 分配记录按「上一趟父矩形」算：本趟父几何已变 ⇒ 不得采用（否则以旧几何盖章），
        // 也不得静默退回纯比例。丢弃本趟记录 → 内核对当前父矩形重算，并在比例分支套 minWidth 下界；
        // 同趟 reconcile 已按当前父矩形重建分配，成员回流入 pending 后恢复「比例 + 最小像素」双约束。
        if (hasAllocation && (allocation.ParentWidth != parentWidth || allocation.ParentHeight != parentHeight))
        {
            RecordAllocationNotAdopted(entity, allocation, parentWidth, parentHeight);
            hasAllocation = false;
        }

        var solved = LayoutSolver.Solve(
            inputs,
            hasAllocation,
            hasAllocation ? ToKernelAllocation(allocation) : LayoutAllocation.None,
            epoch,
            EnforceGeometryContracts);

        if (solved.Status != SolveStatus.Computed)
        {
            // 原生接管（dock 非 Fill）/ 基准未就绪 / 契约拒绝：保持 Pending 等下一趟或等父结算。
            if (solved.Status == SolveStatus.BasisRejected)
                blockedByBasis = EnforceGeometryContracts;
            return false;
        }

        var box = solved.Box;
        var computed = new ComputedLayoutComponent
        {
            Left = box.Left,
            Top = box.Top,
            Width = box.Width,
            Height = box.Height,
            ParentWidth = box.ParentWidth,
            ParentHeight = box.ParentHeight,
            Generation = box.Generation
        };

        LayoutComponentWriter.WriteComputed(_entityManager, entity, computed);
        // 记录本次实际解析到的 DPI（含 0=未知）。是否参与比较由内核按 fixed/DpiSensitive 决定；
        // 纯比例且无 DIP/文本/Stack 依赖的组即使记录了宿主 DPI，也不会因它变化而失效。
        WriteBasisStamp(entity, parentLeft, parentTop, parentWidth, parentHeight,
            deviceDpi: inputs.DeviceDpi,
            knownInputHash: knownInputHash);

        if (!inputs.Constraints.IsFixedPixels && IsContainerEntity(entity))
            AddOrSetContainerSize(entity, computed.Left, computed.Top, computed.Width, computed.Height);

        _entityManager.RemoveComponent<PendingLayoutComponent>(entity);
        MarkLayoutApplied(entity);

        return true;
    }

    /// <summary>记「分配记录未被采用」的聚合事实（一条日志五个样本，禁逐实体刷屏）。</summary>
    private void RecordAllocationNotAdopted(
        Entity entity, in LayoutAllocationComponent allocation, int parentWidth, int parentHeight)
    {
        _allocationNotAdopted++;
        if (_allocationNotAdoptedSample.Count >= 5)
            return;

        _allocationNotAdoptedSample.Add(
            $"{ControlNameOf(entity)}(allocParent={allocation.ParentWidth}x{allocation.ParentHeight}," +
            $"basis={parentWidth}x{parentHeight},allocWidth={allocation.Width},effective={allocation.Effective})");
    }

    private static LayoutAllocation ToKernelAllocation(in LayoutAllocationComponent allocation)
        => new(
            allocation.Left,
            allocation.Top,
            allocation.Width,
            allocation.Height,
            allocation.ParentWidth,
            allocation.ParentHeight,
            allocation.NominalWidth,
            allocation.MinWidthPx,
            allocation.Effective,
            allocation.OverflowPx);

    /// <summary>
    /// 「结算完成」标记的唯一写入点（幂等）：同一实体在同一趟内可能因父几何刷新被二次结算
    /// （ReconcileMinAllocations 把分配变更成员重新入 pending），旧址无条件 AddComponent 会让
    /// ArchetypeManager 抛 'already has component'（EcsGate 审计将其放大为启动失败）。
    /// </summary>
    private void MarkLayoutApplied(Entity entity)
        => _entityManager.AddOrSetComponent(entity, new LayoutAppliedComponent());

    /// <summary>
    /// 契约③·设备 DPI 未知时的唯一裁决点：DIP→像素的分母必须是真实设备 DPI（控件句柄建好后才可读，
    /// 创建期恒 96 只是 DIP 定义基准）。生产入口拒绝换算并保持 Pending；单测缝退参考 DPI。
    /// </summary>
    private bool ResolveUnknownLayoutDpi(Entity entity, ref int dpi, ref bool blocked)
    {
        DpiContractViolations++;
        blocked = EnforceGeometryContracts;
        FrontEndDrivenLog.Log("LayoutContract_dpi_unknown", new
        {
            entity = ControlNameOf(entity),
            reason = "handle_absent_before_host_mount",
            enforced = EnforceGeometryContracts,
        });

        if (EnforceGeometryContracts)
            return false;

        dpi = ProportionalLayoutPolicy.ReferenceDpi;
        return true;
    }

    /// <summary>写基准戳（缓存只在重算成功后推进的唯一落点）。</summary>
    private void WriteBasisStamp(
        Entity entity, int parentLeft, int parentTop, int parentWidth, int parentHeight,
        int deviceDpi = 0, long? knownInputHash = null)
    {
        _entityManager.AddOrSetComponent(entity, new LayoutBasisStampComponent
        {
            ParentLeft = parentLeft,
            ParentTop = parentTop,
            ParentWidth = parentWidth,
            ParentHeight = parentHeight,
            DeviceDpi = deviceDpi,
            // 判定期已算过就直接复用（同一来源、不再二次计算）；Pending 直通/扩展实体无条目时现算。
            InputHash = knownInputHash ?? LayoutDirtyTracker.ComputeInputHash(_entityManager, entity)
        });
    }

    /// <summary>
    /// 「比例 + 最小像素」双约束分配：按父实体分组重算，写入 <see cref="LayoutAllocationComponent"/>。
    /// 仅当组内存在 MinWidthDip &gt; 0 才计算；无最小配置的父容器保持原比例路径（逐值不变）。
    /// <para>分组来源 = 父子索引的子实体（不再每趟全局枚举 ProportionalLayoutComponent）。</para>
    /// </summary>
    private int ReconcileMinAllocations(IReadOnlySet<Entity> parents, HashSet<Entity> pending, long epoch)
    {
        int scans = 0;
        var groups = new Dictionary<Entity, List<Entity>>();

        foreach (var parent in parents)
        {
            List<Entity>? siblings = null;
            foreach (var child in _candidates.ChildrenOf(parent))
            {
                scans++;
                if (!_entityManager.HasComponent<ProportionalLayoutComponent>(child))
                    continue;
                if (IsSplitterPanelEntity(child))
                    continue;
                if (_entityManager.HasComponent<LayoutIntentComponent>(child)
                    || LayoutQuery.IsNativeIntent(_entityManager, child))
                    continue;

                (siblings ??= new List<Entity>()).Add(child);
            }

            if (siblings is not { Count: > 0 })
                continue;

            // 父级 Stack 声明（LY2）：该组子项由排布原语一次产出，与行带路径互斥（不并存两套排布语义）。
            if (_entityManager.TryGetComponent<LayoutStackComponent>(parent, out var stackDeclaration))
            {
                ReconcileStackGroup(parent, stackDeclaration, siblings, pending);
                continue;
            }

            groups[parent] = siblings;
        }

        foreach (var group in groups)
            ReconcileSiblingGroup(group.Key, group.Value, !pending.Contains(group.Key), epoch, pending);

        return scans;
    }

    /// <summary>每实体校正尝试上限（严格减亏才算进展；达上限即停并落显式事实）。</summary>
    private const int SplitterClampMaxAttemptsPerEntity = 3;

    /// <summary>每 scope 校正次数上限（防整数像素边界上「每趟进步 0px」的原地打转）。</summary>
    private const int SplitterClampMaxPerScope = 16;

    /// <summary>上次校正的目标比例与亏空（用于「下一趟是否严格减少」的进展判定）。</summary>
    private readonly record struct SplitterClampAttempt(
        int SplitterPx, int FirstMin, int SecondMin, int Deficit, int Attempts, double Ratio);

    private readonly Dictionary<Entity, SplitterClampAttempt> _splitterClampAttempts = new();

    private readonly Dictionary<string, int> _splitterClampTotalsByScope =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 每次顶层重算开始时开启新的校正代次：totals 与 attempts 都清零；
    /// 同一次 RunPending 的多趟 Reconcile/Compute 仍共享额度与上一趟亏空，下一次独立几何重算不继承。
    /// 同时避免已销毁实体的尝试键跨代次残留，无需订阅 EntityDestroyed。
    /// </summary>
    private void BeginSplitterClampRun()
    {
        _splitterClampTotalsByScope.Clear();
        _splitterClampAttempts.Clear();
    }

    private string ResolveSplitterScope(Entity entity, string requestedScope)
    {
        if (!string.IsNullOrEmpty(requestedScope))
            return requestedScope;
        return _entityManager.TryGetComponent<ScopeComponent>(entity, out var scope)
            && !string.IsNullOrEmpty(scope.Scope)
                ? scope.Scope
                : "(all)";
    }

    /// <summary>测试缝：最近一次行带结算采用的父宽（须来自父实体已结算几何，或布局同一基准解析）。</summary>
    internal int LastBandParentWidth { get; private set; }

    /// <summary>测试缝：最近一次行带结算上报的溢出带数。</summary>
    internal int LastBandOverflowCount { get; private set; }

    /// <summary>
    /// 富余吸收权重解析（SEM1 拆分的唯一兼容点）：<c>GrowPriority == 0</c> 沿用旧语义（= ShrinkPriority）；
    /// <c>&gt;0</c> 显式吸收权重；<c>&lt;0</c> 明确不吸收。内核只接收解析后的显式权重，不感知兼容规则。
    /// </summary>
    internal static int ResolveGrowWeight(in ProportionalLayoutComponent prop)
        => prop.GrowPriority == 0 ? prop.ShrinkPriority : (prop.GrowPriority > 0 ? prop.GrowPriority : 0);

    private void ReconcileSiblingGroup(
        Entity parent, List<Entity> siblings, bool parentSettled, long epoch, HashSet<Entity> pending)
    {
        // 父几何读数与定位同源（LayoutBasisReader 单一父矩形：父 ComputedLayout 优先，ContainerSize 兜底），
        // 不再在分配侧维护第二套「父 ComputedLayout − inset」口径——两套口径正是同面板多套父宽的来源。
        int parentWidth;
        int parentHeight;
        if (!_basis.TryGetParentContainerSize(siblings[0], out _, out _, out parentWidth, out parentHeight)
            || parentWidth <= 0 || parentHeight <= 0)
        {
            return;
        }

        int dpi = _basis.ResolveDpi(members: siblings, parent: parent, useReferenceFallback: true);

        // 最小宽下界 = 声明值；未声明时按字形墨迹求得的文本下界。
        // 进入行带分配的判据：任一成员声明了 minWidth（沿用旧语义），
        // 或任一成员的「文本下界 > 名义比例宽」（该成员必然逐字折行——D1–D5 的触发条件）。
        var minWidths = new int[siblings.Count];
        bool anyMin = false;
        for (int i = 0; i < siblings.Count; i++)
        {
            var prop = _entityManager.GetComponent<ProportionalLayoutComponent>(siblings[i]);
            int minDip = prop.MinWidthDip;
            bool declared = minDip > 0;
            if (!declared)
                minDip = LayoutTextMinWidth.ResolveDip(_basis.TryGetControl(siblings[i]), dpi);

            // 下界不得超过父宽（L14/E7）：刚性下界大于父宽时只能取父宽；
            // 否则「刚性列永不低于下界」会直接生产越界几何（allocated 720 > parent 586）。
            var maxMinDip = (int)Math.Floor(
                parentWidth * (double)ProportionalLayoutPolicy.ReferenceDpi / dpi);
            if (maxMinDip > 0 && minDip > maxMinDip) minDip = maxMinDip;

            minWidths[i] = minDip;

            if (declared)
            {
                anyMin = true;
            }
            else if (minDip > 0
                     && ProportionalLayoutPolicy.ScaleDip(minDip, dpi)
                        > ProportionalLayoutPolicy.Nominal(prop.Width, parentWidth))
            {
                anyMin = true;
            }
        }

        if (!anyMin)
        {
            LastBandParentWidth = 0;
            LastBandOverflowCount = 0;
            foreach (var sibling in siblings)
            {
                if (_entityManager.HasComponent<LayoutAllocationComponent>(sibling))
                    _entityManager.RemoveComponent<LayoutAllocationComponent>(sibling);
            }

            return;
        }

        var parentGeometryCurrent = false;

        // 代次相等 ⇒ 父几何是本趟 RunPending 的产物；否则是上一轮旧宽（溢出判定只认本趟产物）。
        if (_entityManager.TryGetComponent<ComputedLayoutComponent>(parent, out var parentLayout)
            && parentLayout.Width > 0 && parentLayout.Height > 0)
        {
            parentGeometryCurrent = parentLayout.Generation == epoch;
        }

        LastBandParentWidth = parentWidth;

        var slots = new List<ProportionalLayoutPolicy.Slot>(siblings.Count);
        for (int i = 0; i < siblings.Count; i++)
        {
            var sibling = siblings[i];
            var prop = _entityManager.GetComponent<ProportionalLayoutComponent>(sibling);
            slots.Add(new ProportionalLayoutPolicy.Slot(
                sibling,
                prop.Left,
                prop.Top,
                prop.Width,
                prop.Height,
                minWidths[i],
                prop.MinHeightDip,
                prop.ShrinkPriority,
                ResolveGrowWeight(prop)));
        }

        // 溢出是「带」的事实：每带汇总一条，成员明细内附；成员各自保留自身生效约束（ratio/min/shrunk）。
        var bands = ProportionalLayoutPolicy.AllocateBands(parentWidth, parentHeight, dpi, slots);
        foreach (var band in bands)
        {
            foreach (var allocation in band.Members)
            {
                // 分配刷新必须回流：消费者若不在待算集合，旧几何会以「已按新父矩形算过」留在 ECS 里。
                if (StoreAllocation(allocation, parentWidth, parentHeight))
                    pending.Add(allocation.Entity);
            }
        }

        // 父本趟仍在待算集合，或父几何不是本趟产物（旧代次）：只能落分配、不能判溢出——
        // 否则会对「本趟马上要改掉的旧父宽」发出当轮假警报（自动恢复只会让报表看起来自愈过）。
        if (!parentSettled || !parentGeometryCurrent)
        {
            LastBandOverflowCount = 0;
            return;
        }

        // 溢出按**父级**聚合成一行：逐带各一条会把同一 parent 的多次溢出拆成 N 行噪声（本次 8 行 / 3 个 parent），
        // 而处置动作与父级一致。去重键去掉 band.Index（父级一趟只一行/分钟）；
        // 带级明细仅在结构不可容纳（infeasible）时另落，正常溢出由聚合行的 maxOverflowPx 复算。
        var overflowBands = new List<ProportionalLayoutPolicy.BandResult>();
        foreach (var band in bands)
        {
            if (band.OverflowPx > 0)
                overflowBands.Add(band);
        }

        LastBandOverflowCount = overflowBands.Count;
        if (overflowBands.Count == 0)
            return;

        // 上报去重统一经 Common.Diagnostics.LogEmissionGate：键只含 msgId+父，
        // 禁把 bounds/亏空/时间戳放在 key 里（否则 key 空间无界，闸会整表清空）。
        if (!LogEmissionGate.ShouldEmit($"fde:Layout_Band_Overflow|{ControlNameOf(parent)}", 60000))
            return;

        LogBandOverflowSummary(parent, overflowBands);
        foreach (var band in overflowBands)
        {
            if (BandIsInfeasible(band))
                LogBandOverflow(parent, band);
        }
    }

    /// <summary>
    /// 父级 Stack 声明的排布结算（LY2）：一次产出全部子项矩形并写分配记录。
    /// <para>与行带路径互斥：声明存在即由本方法接管该组子项；不存在时本方法与内核 Stack 策略均不在链路上。</para>
    /// <para>溢出只记账（MIG-2 不做压缩/换行/裁剪，动作归 LY3）。</para>
    /// </summary>
    private void ReconcileStackGroup(
        Entity parent, in LayoutStackComponent declaration, List<Entity> children, HashSet<Entity> pending)
    {
        if (!_basis.TryGetParentContainerSize(children[0], out _, out _, out var parentWidth, out var parentHeight)
            || parentWidth <= 0 || parentHeight <= 0)
        {
            return;
        }

        int dpi = _basis.ResolveDpi(members: children, parent: parent, useReferenceFallback: true);

        var allocations = new List<ProportionalLayoutPolicy.Result>(children.Count);
        int overflowPx = StackArrangementPolicy.Arrange(
            _entityManager, declaration, children, parentWidth, parentHeight, dpi, allocations);

        foreach (var allocation in allocations)
        {
            // 与行带路径同一回流口径：分配刷新必须把成员重新入队，否则消费者以旧几何留在 ECS。
            if (StoreAllocation(allocation, parentWidth, parentHeight))
                pending.Add(allocation.Entity);
        }

        if (overflowPx <= 0)
            return;

        if (!LogEmissionGate.ShouldEmit($"fde:Layout_Stack_Overflow|{ControlNameOf(parent)}", 60000))
            return;

        FrontEndDrivenLog.Log("Layout_Stack_Overflow", new
        {
            parent = ControlNameOf(parent),
            parentWidth,
            parentHeight,
            overflowPx,
            memberCount = children.Count,
        });
    }

    /// <summary>
    /// 父级溢出聚合唯一上报点：一条日志汇总该 parent 全部溢出带；带级明细只在结构不可容纳时另落。
    /// <para>口径：<c>maxOverflowPx = max(Σallocated − parentWidth)</c>，与 <see cref="LogBandOverflow"/>
    /// 同一表达式（G5 可复算），不引入策略侧的第二个数值。</para>
    /// </summary>
    private void LogBandOverflowSummary(Entity parent, List<ProportionalLayoutPolicy.BandResult> bands)
    {
        var maxOverflowPx = 0;
        var maxMinSumPx = 0;
        var infeasibleBands = 0;
        var memberCountSum = 0;
        var worstBandTop = 0;
        var parentWidth = 0;
        foreach (var band in bands)
        {
            var allocatedSum = 0;
            var minSum = 0;
            foreach (var member in band.Members)
            {
                allocatedSum += member.Width;
                minSum += member.MinWidthPx;
            }

            var overflowPx = allocatedSum - band.ParentWidth;
            if (overflowPx < 0) overflowPx = 0;
            if (overflowPx > maxOverflowPx)
            {
                maxOverflowPx = overflowPx;
                worstBandTop = band.Top;
            }

            if (minSum > band.ParentWidth) infeasibleBands++;
            if (minSum > maxMinSumPx) maxMinSumPx = minSum;
            memberCountSum += band.Members.Count;
            if (band.ParentWidth > parentWidth) parentWidth = band.ParentWidth;
        }

        FrontEndDrivenLog.Log("Layout_Band_Overflow_Summary", new
        {
            parent = ControlNameOf(parent),
            bandCount = bands.Count,
            infeasibleBands,
            parentWidth,
            maxOverflowPx,
            worstBandTop,
            minSumPx = maxMinSumPx,
            memberCountSum
        });
    }

    /// <summary>结构不可容纳判据：成员最小宽之和已超过父宽（任何压缩/换行/裁剪都无法让整带放下）。</summary>
    private static bool BandIsInfeasible(ProportionalLayoutPolicy.BandResult band)
    {
        var minSum = 0;
        foreach (var member in band.Members)
            minSum += member.MinWidthPx;
        return minSum > band.ParentWidth;
    }

    /// <summary>
    /// 带级溢出唯一上报点：一条日志汇总该带亏空，成员明细作为字段内附（不再逐成员各打一条同源日志）。
    /// <para>溢出量必须能由成员复算（G5）：<c>Σallocated - parentWidth</c> 是唯一口径，
    /// 不再输出策略侧独立算出的第二个数值（历史缺陷：<c>overflowPx=413</c> 与成员 allocated 之和不闭合）。</para>
    /// </summary>
    private void LogBandOverflow(Entity parent, ProportionalLayoutPolicy.BandResult band)
    {
        var members = new List<string>(band.Members.Count);
        var allocatedSum = 0;
        var minSum = 0;
        foreach (var member in band.Members)
        {
            allocatedSum += member.Width;
            minSum += member.MinWidthPx;
            members.Add(
                $"{ControlNameOf(member.Entity)}(nominal={member.NominalWidth},min={member.MinWidthPx},allocated={member.Width},effective={member.Effective})");
        }

        var overflowPx = allocatedSum - band.ParentWidth;
        if (overflowPx < 0)
            overflowPx = 0;

        // 结构不可容纳：成员最小宽之和已超过父宽 ⇒ 任何分配动作（压缩/换行/裁剪，LY3）都无法让整带放下。
        // 这一位把「只发 Warn 的未实现能力」升级为可判定的结构事实，不改变本趟分配结果。
        var infeasible = minSum > band.ParentWidth;

        FrontEndDrivenLog.Log("Layout_Band_Overflow", new
        {
            parent = ControlNameOf(parent),
            bandTop = band.Top,
            bandHeight = band.Height,
            parentWidth = band.ParentWidth,
            overflowPx,
            infeasible,
            minSumPx = minSum,
            memberCount = band.Members.Count,
            members = string.Join(" | ", members)
        });
    }

    /// <summary>
    /// 分割面板内容最小宽校验（任意分割容器复用）：几何已收敛的 splitcontainer 逐个体判定
    /// 「按当前比例切出的两个面板是否装得下各自内容的最小宽」，装不下时落一条带数值的上报。
    /// D1：结论不再写 ECS 组件——<c>SplitterContentFitComponent</c> 全仓零读（唯一写点就是这里），
    /// 三份同形状表示（本方法值对象 / ECS 组件 / Kernel 值对象）收敛掉零消费那份。
    /// </summary>
    private void ValidateSplitterContentFit(string scope, IReadOnlyList<Entity>? entities)
    {
        // 优先按 scope 全量分割容器校验：拖拽只改 SplitterRatioComponent，分割容器自身未必进 pending 集，
        // 只看本趟变更集会漏掉「比例已过界」的新结论。
        IReadOnlyList<Entity> candidates;
        if (!string.IsNullOrEmpty(scope))
        {
            candidates = _candidates.SplittersInScope(scope);
        }
        else if (entities != null)
        {
            candidates = entities;
        }
        else
        {
            return;
        }

        if (candidates.Count == 0)
            return;

        bool ratioCorrected = false;
        foreach (var entity in candidates)
        {
            if (!_entityManager.HasComponent<SplitterRatioComponent>(entity))
                continue;

            int dpi = _basis.ResolveDpi(node: entity, useReferenceFallback: true, useParentFallback: false);

            if (!SplitterContentFitProbe.TryEvaluate(_entityManager, _candidates, entity, dpi, out var fit))
                continue;

            if (TryCorrectSplitterRatio(entity, dpi, scope, in fit, out var corrected))
            {
                fit = corrected;
                ratioCorrected = true;
            }

            ReportSplitterFit(entity, in fit);
        }

        // 比例已在本趟收敛之后改写：补排一轮让子面板按新比例结算（下一趟 fit=fits 即不再请求，最多多一轮）。
        if (ratioCorrected && !string.IsNullOrEmpty(scope))
            AppServiceProvider.Resolve<LayoutSubsystem>()?.RequestReflow(scope);
    }

    /// <summary>
    /// 把「内容装不下」的结论变成后果：亏空可消除时夹取 <see cref="SplitterRatioComponent"/>（唯一消费点）并重判，
    /// 使当前比例落进「两侧内容最小宽都装得下」的可行域。
    /// <para>物理不可满足（两侧最小宽之和 &gt; 可用宽）时不写比例，保留原比例与亏空行——夹取不能掩盖不可满足。</para>
    /// </summary>
    private bool TryCorrectSplitterRatio(
        Entity entity, int dpi, string scope, in SplitterContentFit fit, out SplitterContentFit corrected)
    {
        corrected = fit;
        if (!fit.Determined || fit.Fits)
        {
            _splitterClampAttempts.Remove(entity);
            return false;
        }

        var scopeKey = ResolveSplitterScope(entity, scope);
        var correctedInScope = _splitterClampTotalsByScope.GetValueOrDefault(scopeKey);

        // 进展判定：同一几何/最小宽/比例下，上一次校正后亏空必须严格减少；否则停手并落显式事实，
        // 不拿「再排一次」当兜底（整数像素边界上 22/dim 可能取整后原地不动）。
        var hasPrev = _splitterClampAttempts.TryGetValue(entity, out var prev)
            && prev.SplitterPx == fit.SplitterPx
            && prev.FirstMin == fit.FirstMinContentPx
            && prev.SecondMin == fit.SecondMinContentPx
            && Math.Abs(prev.Ratio - fit.Ratio) < 1e-9;
        int priorAttempts = 0;
        if (hasPrev)
        {
            if (fit.DeficitPx >= prev.Deficit)
            {
                _splitterClampAttempts.Remove(entity);
                LogSplitterClampNoProgress(entity, scopeKey, prev, fit, "no-strict-decrease");
                return false;
            }

            if (prev.Attempts >= SplitterClampMaxAttemptsPerEntity)
            {
                _splitterClampAttempts.Remove(entity);
                LogSplitterClampNoProgress(entity, scopeKey, prev, fit, "attempt-cap");
                return false;
            }

            priorAttempts = prev.Attempts;
        }
        else
        {
            // 输入面变了（尺寸 / 最小宽 / 用户拖拽）⇒ 旧尝试不再代表同一问题。
            _splitterClampAttempts.Remove(entity);
        }

        if (correctedInScope >= SplitterClampMaxPerScope)
        {
            if (LogEmissionGate.ShouldEmit($"fde:Layout_Splitter_ContentFitClampNoProgress|{scopeKey}|scope-cap", 60000))
            {
                // 与 LogSplitterClampNoProgress 同一字段集（已发布模板不可变：上限值由 reason 表达，不新增占位符）。
                FrontEndDrivenLog.Log("Layout_Splitter_ContentFitClampNoProgress", new
                {
                    scope = scopeKey,
                    splitter = ControlNameOf(entity),
                    reason = "scope-cap",
                    beforeRatio = Math.Round(fit.Ratio, 4),
                    afterRatio = Math.Round(fit.Ratio, 4),
                    deficitPx = fit.DeficitPx,
                    previousDeficitPx = hasPrev ? prev.Deficit : fit.DeficitPx,
                    attempts = priorAttempts,
                    epoch = _layoutEpoch,
                });
            }

            return false;
        }

        if (!SplitterContentFitPolicy.TryFitRatio(
                fit.SplitterPx, fit.BarPx, fit.Ratio,
                fit.FirstMinContentPx, fit.SecondMinContentPx, out var fitted))
            return false;

        if (Math.Abs(fitted - fit.Ratio) < 1e-9)
            return false;

        _entityManager.AddOrSetComponentIfChanged(entity, new SplitterRatioComponent { Ratio = fitted });
        if (!SplitterContentFitProbe.TryEvaluate(_entityManager, _candidates, entity, dpi, out var refit))
            return false;

        corrected = refit;
        _splitterClampTotalsByScope[scopeKey] = correctedInScope + 1;

        int attempts = priorAttempts + 1;
        if (corrected.Fits)
            _splitterClampAttempts.Remove(entity);
        else
            _splitterClampAttempts[entity] = new SplitterClampAttempt(
                fit.SplitterPx, fit.FirstMinContentPx, fit.SecondMinContentPx,
                corrected.DeficitPx, attempts, fitted);

        // 低频记账：只记「确实改写了比例」的事实，同一 splitter 60s 一条；亏空不可满足的仍走 Underflow 行。
        if (!LogEmissionGate.ShouldEmit($"fde:Layout_Splitter_ContentFitClamped|{ControlNameOf(entity)}", 60000))
            return true;

        FrontEndDrivenLog.Log("Layout_Splitter_ContentFitClamped", new
        {
            splitter = ControlNameOf(entity),
            beforeRatio = Math.Round(fit.Ratio, 4),
            afterRatio = Math.Round(fitted, 4),
            deficitPx = fit.DeficitPx,
            deficitAfter = corrected.DeficitPx,
            attempts,
            verdictBefore = fit.Verdict,
            splitterPx = fit.SplitterPx,
            bar = fit.BarPx,
            firstMinContentPx = fit.FirstMinContentPx,
            secondMinContentPx = fit.SecondMinContentPx,
        });

        return true;
    }

    /// <summary>校正无进展的显式事实（不允许用重排次数掩盖「一步没动」）。</summary>
    private void LogSplitterClampNoProgress(
        Entity entity, string scopeKey, in SplitterClampAttempt prev, in SplitterContentFit fit,
        string reason)
    {
        if (!LogEmissionGate.ShouldEmit($"fde:Layout_Splitter_ContentFitClampNoProgress|{ControlNameOf(entity)}", 60000))
            return;

        FrontEndDrivenLog.Log("Layout_Splitter_ContentFitClampNoProgress", new
        {
            scope = scopeKey,
            splitter = ControlNameOf(entity),
            reason,
            beforeRatio = Math.Round(prev.Ratio, 4),
            afterRatio = Math.Round(fit.Ratio, 4),
            deficitPx = fit.DeficitPx,
            previousDeficitPx = prev.Deficit,
            attempts = prev.Attempts,
            epoch = _layoutEpoch,
        });
    }

    /// <summary>亏空去重上报；亏空消失即不再上报（去重记录由 LogEmissionGate 时间窗自理）。</summary>
    private void ReportSplitterFit(Entity entity, in SplitterContentFit fit)
    {
        if (!fit.Determined || fit.Fits)
        {
            return;
        }

        // 上报去重统一经 Common.Diagnostics.LogEmissionGate：键只含 msgId+splitter，
        // 不含 verdict/数值/时间戳；同一 splitter 60s 内最多一条，欠账消失不再需要逐条清理去重记录。
        if (!LogEmissionGate.ShouldEmit($"fde:Layout_Splitter_ContentUnderflow|{ControlNameOf(entity)}", 60000))
            return;

        FrontEndDrivenLog.Log("Layout_Splitter_ContentUnderflow", new
        {
            splitter = ControlNameOf(entity),
            verdict = fit.Verdict,
            splitterPx = fit.SplitterPx,
            ratio = Math.Round(fit.Ratio, 4),
            bar = fit.BarPx,
            firstPanelPx = fit.FirstPanelPx,
            firstMinContentPx = fit.FirstMinContentPx,
            secondPanelPx = fit.SecondPanelPx,
            secondMinContentPx = fit.SecondMinContentPx,
            deficitPx = fit.DeficitPx,
        });
    }

    /// <summary>
    /// 结算计时的发射窗口在采样前判定：每个 scope 仅前 <see cref="ComputeTimingRunsPerScope"/> 次**有样本**的结算采样。
    /// 窗口外（或全局计时关闭）返回 null —— 调用方据此不分配样本、不取时间戳，做到关闭态零开销。
    /// 窗口只由非空样本推进（记账在 <see cref="EmitComputeTiming"/>），空转结算不占用窗口。
    /// </summary>
    private TypeTimingAccumulator? BeginComputeTiming(string scope)
    {
        if (_computeTiming == null)
            return null;

        var key = string.IsNullOrEmpty(scope) ? "(all)" : scope;
        var nextRun = (_computeTimingRuns.TryGetValue(key, out var previous) ? previous : 0) + 1;

        return nextRun <= ComputeTimingRunsPerScope ? _computeTiming : null;
    }

    /// <summary>按控件类型聚合的结算耗时发射（每种类型一行；窗口计数在此推进，空样本不占窗口）。</summary>
    private void EmitComputeTiming(string scope, TypeTimingAccumulator? computeTiming)
    {
        if (computeTiming == null || computeTiming.IsEmpty)
            return;

        var key = string.IsNullOrEmpty(scope) ? "(all)" : scope;
        var run = (_computeTimingRuns.TryGetValue(key, out var previous) ? previous : 0) + 1;
        _computeTimingRuns[key] = run;

        computeTiming.Emit(key, run, "compute");
    }

    /// <summary>结算计时的类型键：取实体声明控件类型（与投影侧的物理类型名同口径，缺失记 unknown）。</summary>
    private string ResolveLayoutType(Entity entity)
        => _entityManager.TryGetComponent<ControlTypeComponent>(entity, out var type)
           && !string.IsNullOrEmpty(type.Type)
                ? type.Type
                : "unknown";

    /// <summary>实体侧显示名：空名判定与占位策略走诊断标签单源（<see cref="DiagnosticLabel"/>），
    /// 回落域为实体标识（无名实体仍可定位）。</summary>
    private string ControlNameOf(Entity entity)
        => DiagnosticLabel.Or(
            _entityManager.TryGetComponent<ControlInfoComponent>(entity, out var info) ? info.Name : null,
            entity.ToString());

    /// <summary>写分配记录（值未变化则零写入，保证重复重排幂等）；返回是否发生实际刷新。</summary>
    private bool StoreAllocation(ProportionalLayoutPolicy.Result allocation, int parentWidth, int parentHeight)
    {
        if (!_entityManager.AddOrSetComponentIfChanged(allocation.Entity, new LayoutAllocationComponent
        {
            Left = allocation.Left,
            Top = allocation.Top,
            Width = allocation.Width,
            Height = allocation.Height,
            ParentWidth = parentWidth,
            ParentHeight = parentHeight,
            NominalWidth = allocation.NominalWidth,
            MinWidthPx = allocation.MinWidthPx,
            Effective = allocation.Effective,
            OverflowPx = allocation.OverflowPx
        }))
        {
            return false;
        }

        // 成员自身亏空（分配宽 < 自身最小宽）才是「最小宽度溢出」；行带级亏空由 LogBandOverflow 汇总上报，
        // 不在此逐实体重复（同一带亏空 ≠ 每个成员都溢出）。
        if (allocation.OverflowPx > 0)
        {
            FrontEndDrivenLog.Log("Layout_MinWidth_Overflow", new
            {
                effective = allocation.Effective,
                nominalWidth = allocation.NominalWidth,
                minWidthPx = allocation.MinWidthPx,
                allocatedWidth = allocation.Width,
                overflowPx = allocation.OverflowPx,
                parentWidth
            });
        }

        return true;
    }

    private bool IsContainerEntity(Entity entity)
    {
        if (!_entityManager.TryGetComponent<ControlTypeComponent>(entity, out var typeComp))
            return false;

        return FrontEndDrivenConstants.ContainerTypes.Contains(typeComp.Type ?? string.Empty);
    }

    private bool IsSplitterPanelEntity(Entity entity)
    {
        return _entityManager.HasComponent<SplitterPanelComponent>(entity);
    }

    private void AddOrSetContainerSize(Entity entity, int left, int top, int width, int height)
        => LayoutComponentWriter.WriteContainer(_entityManager, entity, left, top, width, height);

    public void RecalculateAll()
        => RecalculateAll(LayoutEntrySource.Legacy);

    internal void RecalculateAll(LayoutEntrySource source)
    {
        RecordEntry(string.Empty, source);

        var all = _candidates.AllCandidates;
        var recalcSet = new HashSet<Entity>(all);
        MarkPendingForRecalculate(recalcSet);
        DropContainerSize(recalcSet);

        var work = BuildPendingWorkSet(recalcSet, onlyExistingPending: false);
        RunPending(string.Empty, work.Pending, work.Parents, recalcSet.Count, all, null);
    }

    /// <summary>
    /// 「候选集 → 实际 pending + parents」唯一构造点：Update 只收已有 Pending，
    /// RecalculateAll 在调用方补 Pending 后收全量；两者的父链口径完全一致。
    /// </summary>
    private PendingWorkSet BuildPendingWorkSet(IEnumerable<Entity> entities, bool onlyExistingPending)
    {
        var pending = new HashSet<Entity>();
        var parents = new HashSet<Entity>();
        foreach (var entity in entities)
        {
            if (onlyExistingPending && !_entityManager.HasComponent<PendingLayoutComponent>(entity))
                continue;

            pending.Add(entity);
            AddEntityAndParent(entity, parents);
        }

        return new PendingWorkSet(pending, parents);
    }

    private void AddEntityAndParent(Entity entity, HashSet<Entity> parents)
    {
        parents.Add(entity);
        if (_entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentComp)
            && parentComp.ParentEntity.IsValid)
        {
            parents.Add(parentComp.ParentEntity);
        }
    }

    /// <summary>
    /// Phase 2·scope 感知增量重算：仅重算脏块（基准/输入变化的实体 + 其子孙 + 同父兄弟组），
    /// 跨 scope 零误伤（宿主 Resize 触发重排时的正确性前提——否则 Content 重排会用旧 ECS SplitterRatio
    /// 覆盖物理拖拽结果，重演 M1「拖拽被回滚」缺陷）。
    /// scope 为空/空串时回退全量 <see cref="RecalculateAll"/>（兼容旧语义）。
    /// </summary>
    public void RecalculateScope(string scope)
        => RecalculateScope(scope, LayoutEntrySource.Legacy);

    internal void RecalculateScope(string scope, LayoutEntrySource source)
    {
        RecordEntry(scope, source);

        if (string.IsNullOrWhiteSpace(scope))
        {
            RecalculateAll(source);
            return;
        }

        var block = _dirtyTracker.Build(scope);
        if (block.IsEmpty)
        {
            LastWorkStats = LayoutWorkStats.Empty;
            return;
        }

        MarkPendingForRecalculate(block.Entities);
        // 脏块内容器清 ContainerSize，强制按新基准重算（中间容器尺寸不作为跨 scope 的独立真源）。
        DropContainerSize(block.Entities);
        Update(block);
    }

    private void RecordEntry(string scope, LayoutEntrySource source)
    {
        LastEntrySource = source;

        // 契约②：几何重算只允许两条**已声明**入口（内容管线 / 几何反应式子系统）。
        // Legacy = 未分类入口（含单测直调）：生产装配（EnforceGeometryContracts=true）下 fail-closed，
        // 不再「只计数 + Warn 后继续重算」——那会让绕过 LayoutSubsystem 的路径长期存在却仍然绿。
        if (EnforceGeometryContracts
            && source != LayoutEntrySource.GeometrySubsystem
            && source != LayoutEntrySource.ContentPipeline)
        {
            EntryContractViolations++;
            FrontEndDrivenLog.Log("LayoutContract_entry_bypassed", new
            {
                scope = string.IsNullOrEmpty(scope) ? "(all)" : scope,
                source = source.ToString(),
            });
            throw new InvalidOperationException(
                $"布局重算入口违约：source={source}（生产只允许 GeometrySubsystem / ContentPipeline；" +
                "单测缝请以 EnforceGeometryContracts=false 装配）");
        }
    }

    /// <summary>
    /// 置脏：撤 LayoutApplied、补 PendingLayout（已存在则不重复加）。
    /// 只作用于脏块实体——不再「全 scope 无条件置脏」。
    /// </summary>
    private void MarkPendingForRecalculate(IEnumerable<Entity> entities)
    {
        foreach (var entity in entities)
        {
            _entityManager.RemoveComponent<LayoutAppliedComponent>(entity);
            if (!_entityManager.HasComponent<PendingLayoutComponent>(entity))
            {
                _entityManager.AddComponent(entity, new PendingLayoutComponent());
            }
        }
    }

    /// <summary>
    /// 仅清「重算集合内且有父实体」的 ContainerSize；集合由脏块唯一决定。
    /// 直接迭代重算集合（不再全局枚举 ContainerSizeComponent）。
    /// </summary>
    private void DropContainerSize(IReadOnlyCollection<Entity> recalcSet)
    {
        foreach (var entity in recalcSet)
        {
            if (!_entityManager.HasComponent<ParentEntityComponent>(entity))
                continue;

            _entityManager.RemoveComponent<ContainerSizeComponent>(entity);
        }
    }
}
