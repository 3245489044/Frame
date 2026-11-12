#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Common.Diagnostics;
using ECS.Bridge;
using ECS.Core;
using TConfig.ECS.Components;
using FrontEndDriven.ECS.Components;
using FrontEndDriven;
using FrontEndDriven.ControlRender.Diagnostics;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.Diagnostics;
using FrameworkAbstractions.ComponentRegistry;
using ECS.Components;
using Modules.Frameworks.LayoutKernel.Scheduling;

namespace FrontEndDriven.ECS.Systems;

/// <summary>布局重算入口来源（「唯一入口=LayoutSubsystem」契约的可观测证据）。</summary>
internal enum LayoutEntrySource
{
    /// <summary>内容管线 / 单测直调（非几何反应式入口）。</summary>
    Legacy,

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

    /// <summary>脏块判定唯一真源。</summary>
    private readonly LayoutDirtyTracker _dirtyTracker;

    /// <summary>布局结算代次（每次 RunPending 递增；ComputedLayout.Generation 的写入源）。</summary>
    private long _layoutEpoch;

    /// <summary>待后置上报的收敛工作集（按 scope；由 FlushConvergenceReport 消费一次）。</summary>
    private readonly Dictionary<string, PendingReport> _pendingConvergenceReports =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>「报告滞后于投影」的时序闸门：未投影的 scope 只延后，不产出违规结论。</summary>
    private readonly LayoutKernel.Runtime.ProjectionCompletionGate _projectionGate = new();

    /// <summary>延后提示的去重锚（同 scope 同代次只落一条 Debug）。</summary>
    private long _lastDeferredEpoch = -1;
    private string? _lastDeferredScope;

    /// <summary>待上报的收敛工作集 + 产生它的重算代次（代次用于与投影完成度对齐）。</summary>
    private readonly record struct PendingReport(IReadOnlyList<Entity>? Entities, long Epoch);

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
        _dirtyTracker = new LayoutDirtyTracker(_entityManager, _candidates, _basis);
    }

    /// <summary>候选索引（同程序集投影器共享，避免重复全局枚举）。</summary>
    internal LayoutCandidateIndex CandidateIndex => _candidates;

    /// <summary>最近一次重算度量（诊断/取证）。</summary>
    internal LayoutWorkStats LastWorkStats { get; private set; } = LayoutWorkStats.Empty;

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

    /// <summary>内容管线 / 单测入口：只消费显式 Pending（结构变更后的重算），不做几何脏块判定。</summary>
    public void Update()
    {
        var candidates = _candidates.AllCandidates;
        var pending = new HashSet<Entity>();
        var parents = new HashSet<Entity>();
        foreach (var entity in candidates)
        {
            if (!_entityManager.HasComponent<PendingLayoutComponent>(entity))
                continue;
            pending.Add(entity);
            parents.Add(entity);
            if (_entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentComp)
                && parentComp.ParentEntity.IsValid)
            {
                parents.Add(parentComp.ParentEntity);
            }
        }

        if (pending.Count == 0)
            return;

        // 报告口径 = 本次工作集：不得让增量重算以「全进程实体」为分母（否则会替他 scope 的实体报违规）。
        // 本入口只重算、不投影：报告按实体自身 scope 分区登记，由各自 scope 的投影完成点触发上报。
        // 禁止在此补 FlushConvergenceReport(string.Empty)：空 scope 永远不会被任何投影追平，
        // 那会把「延后」变成「静默消失」（比误报更坏）；这是 R1 已封堵的旁路，改回即同一病灶复发。
        RunPending(string.Empty, pending, parents, candidates.Count, pending.ToArray(), null);
    }

    /// <summary>脏块级重算（几何反应式唯一实现）：只置脏/清尺寸/重算/报告脏块内实体。</summary>
    internal void Update(LayoutDirtyBlock block)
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
        int passes = 0;
        int reconcileScans = 0;
        int computeAttempts = 0;
        bool converged = false;
        var basisBlocked = new HashSet<Entity>();
        var epoch = ++_layoutEpoch;
        // 本趟内尺寸真的变了的父实体（用于把「按旧父基准结算过的直接子」重新入队，见 RequeueChildrenWithStaleBasis）
        var resizedParents = new List<Entity>();

        // 收敛判据：本趟零产出即收敛；到上限仍有产出 = 未收敛（显式上报，不把问题留给下一拍）。
        for (; passes < LayoutConvergencePolicy.MaxLayoutPasses; passes++)
        {
            // 待算集合已空 = 本趟必然零产出（等价于确认趟的结果），不再空跑一次兄弟组重算。
            if (pending.Count == 0)
            {
                converged = true;
                break;
            }

            reconcileScans += ReconcileMinAllocations(parents, pending, epoch);

            bool anyComputedThisPass = false;
            foreach (var entity in pending.ToArray())
            {
                computeAttempts++;
                _entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var sizeBefore);
                long? knownHash = knownInputHashes != null && knownInputHashes.TryGetValue(entity, out var h) ? h : null;
                if (TryComputeEntityLayout(entity, knownHash, epoch, out var blockedByBasis))
                {
                    anyComputedThisPass = true;
                    pending.Remove(entity);
                    if (_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var sizeAfter)
                        && (sizeAfter.Width != sizeBefore.Width || sizeAfter.Height != sizeBefore.Height))
                    {
                        resizedParents.Add(entity);
                    }
                }
                else if (blockedByBasis)
                {
                    basisBlocked.Add(entity);
                }
            }

            if (anyComputedThisPass && resizedParents.Count > 0)
                RequeueChildrenWithStaleBasis(resizedParents, pending);

            if (!anyComputedThisPass)
            {
                converged = true;
                break;
            }
        }

        // 「基准未就绪（声明值兜底被契约拒绝）」是排队事实，不是布局缺陷：不得计入 missing 触发违规。
        // 首显固定顺序为 Creation 先于挂载，此时 root 尚无可解析的物理宿主——每次首显都会误报一次违规。
        var reportSet = reportEntities;
        if (basisBlocked.Count > 0 && reportSet != null)
        {
            var filtered = new List<Entity>(reportSet.Count);
            foreach (var entity in reportSet)
            {
                if (!basisBlocked.Contains(entity))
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

        LastWorkStats = new LayoutWorkStats(
            candidateCount,
            passes,
            converged,
            pending.Count,
            reconcileScans,
            computeAttempts,
            report.Total);

        // 分割面板内容最小宽校验：几何已在本趟收敛，按真几何 + 子树声明最小宽给出结论（组件 + 数值）。
        ValidateSplitterContentFit(scope, reportSet);

        if (!converged)
        {
            FrontEndDrivenLog.Log("LayoutConvergenceCycle_violated", new
            {
                scope = string.IsNullOrEmpty(scope) ? "(all)" : scope,
                passes,
                maxPasses = LayoutConvergencePolicy.MaxLayoutPasses,
                remaining = pending.Count,
                dirty = candidateCount,
            });
        }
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

    private bool TryComputeEntityLayout(Entity entity, long? knownInputHash, long epoch, out bool blockedByBasis)
    {
        blockedByBasis = false;
        if (!_basis.TryGetParentContainerSize(entity,
            out var parentLeft, out var parentTop, out var parentWidth, out var parentHeight,
            out var selfBasisSource))
        {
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

        // P1·固定布局：layout.intent=fixed 的 DIP 声明值按宿主 DPI 折算像素，
        // 参与 ComputedLayout 真源（此前固定控件只有 PixelLayout 组件、永不生 ComputedLayout，
        // 物理尺寸由 WinForms 默认值决定 → 无法统一改版式）。
        if (LayoutQuery.IsFixedPixels(_entityManager, entity))
            return TryComputeFixedLayout(entity, parentLeft, parentTop, parentWidth, parentHeight, epoch, knownInputHash, out blockedByBasis);

        ComputedLayoutComponent computed;
        if (IsSplitterPanelEntity(entity))
        {
            if (!SplitterLayoutSolver.TryCompute(_entityManager, entity, parentLeft, parentTop, parentWidth, parentHeight, out computed))
            {
                return false;
            }

            computed.Generation = epoch;
        }
        else if (LayoutQuery.IsDockIntent(_entityManager, entity))
        {
            // A2·dock 真源：dock=Fill 实体（容器默认布局语义）按父客户区结算（与 WinForms Dock=Fill 对齐），
            // 空载容器（autoLoad=false）在 ECS 真源中即获得尺寸，不再静默 0x0。
            // 父尺寸未就绪 → 返回 false 保持 Pending，由收敛循环在父面板结算后重试（避免写入 0 尺寸假真相）。
            // 非 Fill dock（Top/Bottom/Left/Right）由原生 Dock 排布，尺寸真源不在此结算（保持现状）。
            if (!LayoutQuery.IsFillDock(_entityManager, entity)
                || parentWidth <= 0 || parentHeight <= 0)
            {
                return false;
            }

            computed = new ComputedLayoutComponent
            {
                Left = parentLeft,
                Top = parentTop,
                Width = parentWidth,
                Height = parentHeight,
                ParentWidth = parentWidth,
                ParentHeight = parentHeight,
                Generation = epoch
            };
        }
        else
        {
            var propLayout = _entityManager.GetComponent<ProportionalLayoutComponent>(entity);

            int boxLeft;
            int boxTop;
            int boxWidth;
            int boxHeight;

            // 「比例 + 最小像素」双约束：有分配记录时优先采用（含最小宽下界与超额回收结果）；
            // 无最小配置的实体不产生记录 → 走原公式，逐值不变（其它面板零影响）。
            if (_entityManager.TryGetComponent<LayoutAllocationComponent>(entity, out var allocation))
            {
                // 分配与定位必须同一父矩形：父宽不符 = 该分配按旧父矩形算的旧几何，不得盖章（保持 Pending 等本趟重建）。
                if (allocation.ParentWidth != parentWidth || allocation.ParentHeight != parentHeight)
                    return false;

                boxLeft = allocation.Left;
                boxTop = allocation.Top;
                boxWidth = allocation.Width;
                boxHeight = allocation.Height;
            }
            else
            {
                boxLeft = (int)(propLayout.Left * parentWidth);
                boxTop = (int)(propLayout.Top * parentHeight);
                boxWidth = (int)(propLayout.Width * parentWidth);
                boxHeight = (int)(propLayout.Height * parentHeight);
            }

            // 叶控件固有高度（ComboBox 等固定高控件不服从分配高）：有物理回流值时以它为外框高，
            // 并在声明盒内垂直居中——WinForms 对固定高控件贴顶绘制，同排标签按盒中心居中，两者中心差 (盒高−固有高)/2。
            if (_entityManager.TryGetComponent<LayoutIntrinsicHeightComponent>(entity, out var intrinsic)
                && intrinsic.HeightPx > 0 && intrinsic.HeightPx < boxHeight)
            {
                boxTop += (boxHeight - intrinsic.HeightPx) / 2;
                boxHeight = intrinsic.HeightPx;
            }

            computed = new ComputedLayoutComponent
            {
                Left = parentLeft + boxLeft,
                Top = parentTop + boxTop,
                Width = boxWidth,
                Height = boxHeight,
                ParentWidth = parentWidth,
                ParentHeight = parentHeight,
                Generation = epoch
            };
        }

        LayoutComponentWriter.WriteComputed(_entityManager, entity, computed);
        WriteBasisStamp(entity, parentLeft, parentTop, parentWidth, parentHeight, knownInputHash: knownInputHash);

        if (IsContainerEntity(entity) || IsSplitterPanelEntity(entity))
        {
            AddOrSetContainerSize(entity, computed.Left, computed.Top, computed.Width, computed.Height);
        }


        _entityManager.RemoveComponent<PendingLayoutComponent>(entity);
        MarkLayoutApplied(entity);

        return true;
    }

    /// <summary>
    /// 「结算完成」标记的唯一写入点（幂等）：同一实体在同一趟内可能因父几何刷新被二次结算
    /// （ReconcileMinAllocations 把分配变更成员重新入 pending），旧址无条件 AddComponent 会让
    /// ArchetypeManager 抛 'already has component'（EcsGate 审计将其放大为启动失败）。
    /// </summary>
    private void MarkLayoutApplied(Entity entity)
        => _entityManager.AddOrSetComponent(entity, new LayoutAppliedComponent());

    /// <summary>
    /// 固定布局结算：PixelLayout 声明值（DIP）→ 物理像素（宿主 DeviceDpi，控件未就绪回退父 DPI；仍未知则不换算）。
    /// 与比例布局共用 ComputedLayout 真源，供投影/快照/检查统一消费。
    /// </summary>
    private bool TryComputeFixedLayout(
        Entity entity, int parentLeft, int parentTop, int parentWidth, int parentHeight, long epoch, long? knownInputHash,
        out bool blockedByBasis)
    {
        blockedByBasis = false;
        if (parentWidth <= 0 || parentHeight <= 0)
            return false;

        var pixel = _entityManager.GetComponent<PixelLayoutComponent>(entity);

        var dpi = _basis.ResolveDeviceDpi(entity);
        if (dpi <= 0 && _entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parent)
            && parent.ParentEntity.IsValid)
        {
            dpi = _basis.ResolveDeviceDpi(parent.ParentEntity);
        }

        if (dpi <= 0 && !ResolveUnknownLayoutDpi(entity, ref dpi, ref blockedByBasis))
            return false;

        int ToPixels(int value) => pixel.Unit == 1 ? value : ProportionalLayoutPolicy.ScaleDip(value, dpi);

        var computed = new ComputedLayoutComponent
        {
            Left = parentLeft + ToPixels(pixel.Left),
            Top = parentTop + ToPixels(pixel.Top),
            Width = ToPixels(pixel.Width),
            Height = ToPixels(pixel.Height),
            ParentWidth = parentWidth,
            ParentHeight = parentHeight,
            Generation = epoch
        };

        LayoutComponentWriter.WriteComputed(_entityManager, entity, computed);
        WriteBasisStamp(entity, parentLeft, parentTop, parentWidth, parentHeight, dpi, knownInputHash);
        _entityManager.RemoveComponent<PendingLayoutComponent>(entity);
        MarkLayoutApplied(entity);
        return true;
    }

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

    /// <summary>测试缝：最近一次分割面板内容最小宽校验结论（含数值与 verdict）。</summary>
    internal SplitterContentFit? LastSplitterFit { get; private set; }

    /// <summary>内容最小宽不足的判定次数（去重后；0 = 所有可判定分割面板均装得下内容）。</summary>
    internal int SplitterContentUnderflowCount { get; private set; }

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
        bool anyMin = false;
        foreach (var sibling in siblings)
        {
            if (_entityManager.GetComponent<ProportionalLayoutComponent>(sibling).MinWidthDip > 0)
            {
                anyMin = true;
                break;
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

        // 父几何读数与定位同源（LayoutBasisReader 单一父矩形：父 ComputedLayout 优先，ContainerSize 兜底），
        // 不再在分配侧维护第二套「父 ComputedLayout − inset」口径——两套口径正是同面板多套父宽的来源。
        int parentWidth;
        int parentHeight;
        var parentGeometryCurrent = false;
        if (!_basis.TryGetParentContainerSize(siblings[0], out _, out _, out parentWidth, out parentHeight)
            || parentWidth <= 0 || parentHeight <= 0)
        {
            return;
        }

        // 代次相等 ⇒ 父几何是本趟 RunPending 的产物；否则是上一轮旧宽（溢出判定只认本趟产物）。
        if (_entityManager.TryGetComponent<ComputedLayoutComponent>(parent, out var parentLayout)
            && parentLayout.Width > 0 && parentLayout.Height > 0)
        {
            parentGeometryCurrent = parentLayout.Generation == epoch;
        }

        LastBandParentWidth = parentWidth;

        int dpi = 0;
        foreach (var sibling in siblings)
            dpi = Math.Max(dpi, _basis.ResolveDeviceDpi(sibling));

        if (dpi <= 0 && _entityManager.TryGetComponent<ParentEntityComponent>(siblings[0], out var parentComp))
            dpi = _basis.ResolveDeviceDpi(parentComp.ParentEntity);

        if (dpi <= 0)
            dpi = ProportionalLayoutPolicy.ReferenceDpi;

        var slots = new List<ProportionalLayoutPolicy.Slot>(siblings.Count);
        foreach (var sibling in siblings)
        {
            var prop = _entityManager.GetComponent<ProportionalLayoutComponent>(sibling);
            slots.Add(new ProportionalLayoutPolicy.Slot(
                sibling,
                prop.Left,
                prop.Top,
                prop.Width,
                prop.Height,
                prop.MinWidthDip,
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

        int overflowCount = 0;
        foreach (var band in bands)
        {
            if (band.OverflowPx <= 0)
                continue;

            overflowCount++;

            // 上报去重统一经 Common.Diagnostics.LogEmissionGate：键只含 msgId+父+带序号，
            // 禁把 bounds/亏空/时间戳放进 key（否则 key 空间无界，闸会整表清空）。
            if (!LogEmissionGate.ShouldEmit($"fde:Layout_Band_Overflow|{ControlNameOf(parent)}|{band.Index}", 60000))
                continue;

            LogBandOverflow(parent, band);
        }

        LastBandOverflowCount = overflowCount;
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

        int dpi = 0;
        foreach (var child in children)
            dpi = Math.Max(dpi, _basis.ResolveDeviceDpi(child));

        if (dpi <= 0)
            dpi = _basis.ResolveDeviceDpi(parent);

        if (dpi <= 0)
            dpi = ProportionalLayoutPolicy.ReferenceDpi;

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

    /// <summary>带级溢出唯一上报点：一条日志汇总该带亏空，成员明细作为字段内附（不再逐成员各打一条同源日志）。</summary>
    private void LogBandOverflow(Entity parent, ProportionalLayoutPolicy.BandResult band)
    {
        var members = new List<string>(band.Members.Count);
        foreach (var member in band.Members)
        {
            members.Add(
                $"{ControlNameOf(member.Entity)}(nominal={member.NominalWidth},min={member.MinWidthPx},allocated={member.Width},effective={member.Effective})");
        }

        FrontEndDrivenLog.Log("Layout_Band_Overflow", new
        {
            parent = ControlNameOf(parent),
            bandTop = band.Top,
            bandHeight = band.Height,
            parentWidth = band.ParentWidth,
            overflowPx = band.OverflowPx,
            memberCount = band.Members.Count,
            members = string.Join(" | ", members)
        });
    }

    /// <summary>
    /// 分割面板内容最小宽校验（任意分割容器复用）：几何已收敛的 splitcontainer 逐个体判定
    /// 「按当前比例切出的两个面板是否装得下各自内容的最小宽」，结论与数值写入
    /// <see cref="SplitterContentFitComponent"/>（ECS 真源），装不下时落一条带数值的上报。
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

        foreach (var entity in candidates)
        {
            if (!_entityManager.HasComponent<SplitterRatioComponent>(entity))
                continue;

            int dpi = _basis.ResolveDeviceDpi(entity);
            if (dpi <= 0)
                dpi = ProportionalLayoutPolicy.ReferenceDpi;

            if (!SplitterContentFitProbe.TryEvaluate(_entityManager, _candidates, entity, dpi, out var fit))
                continue;

            LastSplitterFit = fit;
            StoreSplitterFit(entity, in fit);
        }
    }

    /// <summary>落结论组件（值未变零写入）+ 亏空去重上报；亏空消失即清理去重记录。</summary>
    private void StoreSplitterFit(Entity entity, in SplitterContentFit fit)
    {
        if (!_entityManager.TryGetComponent<SplitterContentFitComponent>(entity, out var existing)
            || existing.Determined != fit.Determined
            || existing.Fits != fit.Fits
            || existing.SplitterPx != fit.SplitterPx
            || existing.BarPx != fit.BarPx
            || existing.Ratio != fit.Ratio
            || existing.FirstPanelPx != fit.FirstPanelPx
            || existing.SecondPanelPx != fit.SecondPanelPx
            || existing.FirstMinContentPx != fit.FirstMinContentPx
            || existing.SecondMinContentPx != fit.SecondMinContentPx
            || existing.DeficitPx != fit.DeficitPx
            || !string.Equals(existing.Verdict, fit.Verdict, StringComparison.Ordinal))
        {
            _entityManager.AddOrSetComponent(entity, new SplitterContentFitComponent
            {
                Determined = fit.Determined,
                Fits = fit.Fits,
                SplitterPx = fit.SplitterPx,
                BarPx = fit.BarPx,
                Ratio = fit.Ratio,
                FirstPanelPx = fit.FirstPanelPx,
                SecondPanelPx = fit.SecondPanelPx,
                FirstMinContentPx = fit.FirstMinContentPx,
                SecondMinContentPx = fit.SecondMinContentPx,
                DeficitPx = fit.DeficitPx,
                Verdict = fit.Verdict
            });
        }

        if (!fit.Determined || fit.Fits)
        {
            return;
        }

        // 上报去重统一经 Common.Diagnostics.LogEmissionGate：键只含 msgId+splitter，
        // 不含 verdict/数值/时间戳；同一 splitter 60s 内最多一条，欠账消失不再需要逐条清理去重记录。
        if (!LogEmissionGate.ShouldEmit($"fde:Layout_Splitter_ContentUnderflow|{ControlNameOf(entity)}", 60000))
            return;

        SplitterContentUnderflowCount++;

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

    private string ControlNameOf(Entity entity)
        => _entityManager.TryGetComponent<ControlInfoComponent>(entity, out var info)
            && !string.IsNullOrEmpty(info.Name)
                ? info.Name
                : entity.ToString();

    /// <summary>写分配记录（值未变化则零写入，保证重复重排幂等）；返回是否发生实际刷新。</summary>
    private bool StoreAllocation(ProportionalLayoutPolicy.Result allocation, int parentWidth, int parentHeight)
    {
        if (_entityManager.TryGetComponent<LayoutAllocationComponent>(allocation.Entity, out var existing)
            && existing.Left == allocation.Left
            && existing.Top == allocation.Top
            && existing.Width == allocation.Width
            && existing.Height == allocation.Height
            && existing.ParentWidth == parentWidth
            && existing.ParentHeight == parentHeight
            && existing.NominalWidth == allocation.NominalWidth
            && existing.MinWidthPx == allocation.MinWidthPx
            && existing.OverflowPx == allocation.OverflowPx
            && string.Equals(existing.Effective, allocation.Effective, StringComparison.Ordinal))
        {
            return false;
        }

        _entityManager.AddOrSetComponent(allocation.Entity, new LayoutAllocationComponent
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
        });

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

        var parents = new HashSet<Entity>();
        foreach (var entity in recalcSet)
        {
            parents.Add(entity);
            if (_entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentComp)
                && parentComp.ParentEntity.IsValid)
            {
                parents.Add(parentComp.ParentEntity);
            }
        }

        RunPending(string.Empty, recalcSet, parents, recalcSet.Count, all, null);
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

        // 契约②：几何反应式重算的唯一入口是 LayoutSubsystem。
        if (EnforceGeometryContracts && source != LayoutEntrySource.GeometrySubsystem)
        {
            EntryContractViolations++;
            FrontEndDrivenLog.Log("LayoutContract_entry_bypassed", new
            {
                scope = string.IsNullOrEmpty(scope) ? "(all)" : scope,
                source = source.ToString(),
            });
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
