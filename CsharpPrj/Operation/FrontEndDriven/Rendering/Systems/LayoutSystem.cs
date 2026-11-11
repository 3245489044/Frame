
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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

namespace FrontEndDriven.ECS.Systems;

public class LayoutSystem
{
    private readonly EntityManager _entityManager;

    /// <summary>基准解析（父容器可达成显示区 / root 自身基准 / 物理 DPI）；由本系统构造注入解析器与控件池。</summary>
    private readonly LayoutBasisReader _basis;

    /// <summary>注入统一同步父容器可达成显示区解析器（TabControl 自动扣页签条+边框 inset）；测试态可传 null 走父 ContainerSize 单跳兜底。</summary>
    public LayoutSystem(EntityManager entityManager, ContainerBasisResolver? basisResolver, ControlPool? controlPool = null)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _basis = new LayoutBasisReader(_entityManager, basisResolver, controlPool);
    }

    public void Update()
    {
        // S12：候选集只物化一次作为工作集；每趟对「未完成子集」迭代，结算成功即移出，
        // 不再在每趟重新全量枚举三组 GetEntities（原实现每趟重复查询，上限 17 次）。
        var pending = new HashSet<Entity>(GetLayoutPendingEntities());
        if (pending.Count == 0)
            return;

        // 收敛循环：父先子后由 ContainerBasisResolver 在单趟内保证（父基准未就绪的子以 Pending 保持，
        // 收敛循环按深度推进重试）。不再需要独立的「深度排序预结算」趟——同一批实体由收敛循环重算至无变化。
        for (int pass = 0; pass < LayoutConvergencePolicy.MaxLayoutPasses; pass++)
        {
            // 每趟先按父容器重算「比例 + 最小像素」分配：父尺寸在本趟追平后，子分配下一趟即收敛。
            ReconcileMinAllocations();

            bool anyComputedThisPass = false;

            foreach (var entity in pending.ToArray())
            {
                if (TryComputeEntityLayout(entity))
                {
                    anyComputedThisPass = true;
                    pending.Remove(entity);
                }
            }

            if (!anyComputedThisPass)
                break;
        }

        // M1·结果契约：每次布局计算后断言收敛（缺失/0 尺寸实体显式 Warning，Info 常开）
        LayoutConvergenceReport.Report(_entityManager);
    }

    /// <summary>
    /// 布局计算候选集唯一口径：比例布局 ∨ dock=Fill ∨ 定点布局；<paramref name="scope"/> 为空表示全部作用域。
    /// <para>「置脏 / 清 ContainerSize / 逐趟计算」三个环节统一消费本口径，禁止各自另写一份集合
    /// （历史缺陷：RecalculateAll 只置脏「比例∨定点」却清全部 ContainerSize → dock=Fill 容器尺寸被清空且永不重建）。</para>
    /// dock=Fill 容器的尺寸真源在此结算：此前无 ProportionalLayoutComponent 而不在计算集合内 → 永无
    /// ComputedLayoutComponent → ECS 真源 0x0。anchor 意图由原生 Anchor 接管，不参与 ECS 尺寸计算。
    /// </summary>
    private IEnumerable<Entity> GetLayoutCandidates(string? scope)
    {
        foreach (var entity in _entityManager.GetEntities<ProportionalLayoutComponent>())
        {
            if (IsInScope(entity, scope))
                yield return entity;
        }

        // R1·仅 dock=Fill 参与结算：候选集合与 TryComputeEntityLayout 结算条件对齐，
        // 排除非 Fill dock（原生 Dock 接管）被错误打上 Pending 而永不结算的空转。
        foreach (var entity in _entityManager.GetEntities<LayoutIntentComponent>())
        {
            if (LayoutQuery.IsFillDock(_entityManager, entity) && IsInScope(entity, scope))
                yield return entity;
        }

        // P1·固定布局：父基准/DPI 变化时重新折算。
        foreach (var entity in _entityManager.GetEntities<PixelLayoutComponent>())
        {
            if (LayoutQuery.IsFixedPixels(_entityManager, entity) && IsInScope(entity, scope))
                yield return entity;
        }
    }

    private bool IsInScope(Entity entity, string? scope)
        => string.IsNullOrWhiteSpace(scope) || LayoutQuery.IsInScope(_entityManager, entity, scope);

    /// <summary>待计算集 = 候选集中仍未结算（带 PendingLayout）的实体。</summary>
    private IEnumerable<Entity> GetLayoutPendingEntities()
        => GetLayoutCandidates(null)
            .Where(e => _entityManager.HasComponent<PendingLayoutComponent>(e))
            .Distinct();

    private bool TryComputeEntityLayout(Entity entity)
    {
        if (!_basis.TryGetParentContainerSize(entity,
            out var parentLeft, out var parentTop, out var parentWidth, out var parentHeight))
        {
            return false;
        }

        // P1·固定布局：layout.intent=fixed 的 DIP 声明值按宿主 DPI 折算像素，
        // 参与 ComputedLayout 真源（此前固定控件只有 PixelLayout 组件、永不生 ComputedLayout，
        // 物理尺寸由 WinForms 默认值决定 → 无法统一改版式）。
        if (LayoutQuery.IsFixedPixels(_entityManager, entity))
            return TryComputeFixedLayout(entity, parentLeft, parentTop, parentWidth, parentHeight);

        ComputedLayoutComponent computed;
        if (IsSplitterPanelEntity(entity))
        {
            if (!SplitterLayoutSolver.TryCompute(_entityManager, entity, parentLeft, parentTop, parentWidth, parentHeight, out computed))
            {
                return false;
            }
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
                ParentHeight = parentHeight
            };
        }
        else
        {
            var propLayout = _entityManager.GetComponent<ProportionalLayoutComponent>(entity);

            // 「比例 + 最小像素」双约束：有分配记录时优先采用（含最小宽下界与超额回收结果）；
            // 无最小配置的实体不产生记录 → 走原公式，逐值不变（其它面板零影响）。
            if (_entityManager.TryGetComponent<LayoutAllocationComponent>(entity, out var allocation))
            {
                computed = new ComputedLayoutComponent
                {
                    Left = parentLeft + allocation.Left,
                    Top = parentTop + allocation.Top,
                    Width = allocation.Width,
                    Height = allocation.Height,
                    ParentWidth = parentWidth,
                    ParentHeight = parentHeight
                };
            }
            else
            {
                computed = new ComputedLayoutComponent
                {
                    Left = parentLeft + (int)(propLayout.Left * parentWidth),
                    Top = parentTop + (int)(propLayout.Top * parentHeight),
                    Width = (int)(propLayout.Width * parentWidth),
                    Height = (int)(propLayout.Height * parentHeight),
                    ParentWidth = parentWidth,
                    ParentHeight = parentHeight
                };
            }
        }

        _entityManager.AddOrSetComponent(entity, computed);

        if (IsContainerEntity(entity) || IsSplitterPanelEntity(entity))
        {
            AddOrSetContainerSize(entity, computed.Left, computed.Top, computed.Width, computed.Height);
        }


        _entityManager.RemoveComponent<PendingLayoutComponent>(entity);
        _entityManager.AddComponent(entity, new LayoutAppliedComponent());

        return true;
    }

    /// <summary>
    /// 固定布局结算：PixelLayout 声明值（DIP）→ 物理像素（宿主 DeviceDpi，控件未就绪回退父 DPI，再回退 96）。
    /// 与比例布局共用 ComputedLayout 真源，供投影/快照/检查统一消费。
    /// </summary>
    private bool TryComputeFixedLayout(Entity entity, int parentLeft, int parentTop, int parentWidth, int parentHeight)
    {
        if (parentWidth <= 0 || parentHeight <= 0)
            return false;

        var pixel = _entityManager.GetComponent<PixelLayoutComponent>(entity);

        var dpi = _basis.ResolveDeviceDpi(entity);
        if (dpi <= 0 && _entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parent)
            && parent.ParentEntity.IsValid)
        {
            dpi = _basis.ResolveDeviceDpi(parent.ParentEntity);
        }

        if (dpi <= 0)
            dpi = ProportionalLayoutPolicy.ReferenceDpi;

        int ToPixels(int value) => pixel.Unit == 1 ? value : ProportionalLayoutPolicy.ScaleDip(value, dpi);

        var computed = new ComputedLayoutComponent
        {
            Left = parentLeft + ToPixels(pixel.Left),
            Top = parentTop + ToPixels(pixel.Top),
            Width = ToPixels(pixel.Width),
            Height = ToPixels(pixel.Height),
            ParentWidth = parentWidth,
            ParentHeight = parentHeight
        };

        _entityManager.AddOrSetComponent(entity, computed);
        _entityManager.RemoveComponent<PendingLayoutComponent>(entity);
        _entityManager.AddComponent(entity, new LayoutAppliedComponent());
        return true;
    }

    /// <summary>
    /// 「比例 + 最小像素」双约束分配：按父实体分组重算，写入 <see cref="LayoutAllocationComponent"/>。
    /// 仅当组内存在 MinWidthDip &gt; 0 才计算；无最小配置的父容器保持原比例路径（逐值不变）。
    /// </summary>
    private void ReconcileMinAllocations()
    {
        var groups = new Dictionary<Entity, List<Entity>>();

        foreach (var entity in _entityManager.GetEntities<ProportionalLayoutComponent>())
        {
            if (IsSplitterPanelEntity(entity))
                continue;
            if (_entityManager.HasComponent<LayoutIntentComponent>(entity)
                || LayoutQuery.IsNativeIntent(_entityManager, entity))
                continue;
            if (!_entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parent)
                || !parent.ParentEntity.IsValid)
                continue;

            if (!groups.TryGetValue(parent.ParentEntity, out var siblings))
            {
                siblings = new List<Entity>();
                groups[parent.ParentEntity] = siblings;
            }

            siblings.Add(entity);
        }

        foreach (var group in groups)
            ReconcileSiblingGroup(group.Key, group.Value);
    }

    /// <summary>
    /// 行带级溢出上报去重：key = 父实体 → 当前仍在溢出的带签名集合。
    /// 同一带（成员集合/位置/亏空不变）只上报一次；亏空消失或形态变化后再次溢出会重新上报。
    /// </summary>
    private readonly Dictionary<Entity, HashSet<string>> _reportedBandOverflow = new();

    private void ReconcileSiblingGroup(Entity parent, List<Entity> siblings)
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
            _reportedBandOverflow.Remove(parent);
            foreach (var sibling in siblings)
            {
                if (_entityManager.HasComponent<LayoutAllocationComponent>(sibling))
                    _entityManager.RemoveComponent<LayoutAllocationComponent>(sibling);
            }

            return;
        }

        if (!_basis.TryGetParentContainerSize(siblings[0], out _, out _, out var parentWidth, out var parentHeight)
            || parentWidth <= 0 || parentHeight <= 0)
            return;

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
                prop.ShrinkPriority));
        }

        var overflowBands = new HashSet<string>(StringComparer.Ordinal);
        _reportedBandOverflow.TryGetValue(parent, out var previouslyReported);

        // 溢出是「带」的事实：每带汇总一条，成员明细内附；成员各自保留自身生效约束（ratio/min/shrunk）。
        foreach (var band in ProportionalLayoutPolicy.AllocateBands(parentWidth, parentHeight, dpi, slots))
        {
            foreach (var allocation in band.Members)
                StoreAllocation(allocation);

            if (band.OverflowPx <= 0)
                continue;

            string key = BandOverflowKey(band);
            overflowBands.Add(key);

            if (previouslyReported != null && previouslyReported.Contains(key))
                continue;

            LogBandOverflow(parent, band);
        }

        if (overflowBands.Count == 0)
            _reportedBandOverflow.Remove(parent);
        else
            _reportedBandOverflow[parent] = overflowBands;
    }

    /// <summary>行带溢出上报签名：成员身份 + 位置 + 亏空；任一变化即视为新事实（重新上报）。</summary>
    private static string BandOverflowKey(ProportionalLayoutPolicy.BandResult band)
    {
        var members = new List<string>(band.Members.Count);
        foreach (var member in band.Members)
            members.Add(member.Entity.ToString());

        return $"{band.Index}|{band.Top}|{band.OverflowPx}|{string.Join(',', members)}";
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

    private string ControlNameOf(Entity entity)
        => _entityManager.TryGetComponent<ControlInfoComponent>(entity, out var info)
            && !string.IsNullOrEmpty(info.Name)
                ? info.Name
                : entity.ToString();

    /// <summary>写分配记录（值未变化则零写入，保证重复重排幂等）。</summary>
    private void StoreAllocation(ProportionalLayoutPolicy.Result allocation)
    {
        if (_entityManager.TryGetComponent<LayoutAllocationComponent>(allocation.Entity, out var existing)
            && existing.Left == allocation.Left
            && existing.Top == allocation.Top
            && existing.Width == allocation.Width
            && existing.Height == allocation.Height
            && existing.NominalWidth == allocation.NominalWidth
            && existing.MinWidthPx == allocation.MinWidthPx
            && existing.OverflowPx == allocation.OverflowPx
            && string.Equals(existing.Effective, allocation.Effective, StringComparison.Ordinal))
        {
            return;
        }

        _entityManager.AddOrSetComponent(allocation.Entity, new LayoutAllocationComponent
        {
            Left = allocation.Left,
            Top = allocation.Top,
            Width = allocation.Width,
            Height = allocation.Height,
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
                overflowPx = allocation.OverflowPx
            });
        }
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
    {
        var newSize = new ContainerSizeComponent
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height
        };

        if (_entityManager.TryGetComponent<ContainerSizeComponent>(entity, out var current)
            && current.Left == left && current.Top == top
            && current.Width == width && current.Height == height)
        {
            return;
        }

        _entityManager.AddOrSetComponent(entity, newSize);
    }

    public void RecalculateAll()
    {
        // P1·固定布局随全量重算一并置脏：DPI/宿主基准变化时 DIP 声明值需重新折算像素。
        Recalculate(GetLayoutCandidates(scope: null));
    }

    /// <summary>
    /// Phase 2·scope 感知增量重算：仅把 <paramref name="scope"/> 内的布局候选实体（比例 + dock=Fill + 定点）置脏并重算，
    /// 防止「Content 宿主重排误重算 MainLayout splitter」等跨 scope 误伤（宿主 Resize 触发重排时的正确性前提——
    /// 否则 Content 重排会用旧 ECS SplitterRatio 覆盖物理拖拽结果，重演 M1「拖拽被回滚」缺陷）。
    /// scope 为空/空串时回退全量 <see cref="RecalculateAll"/>（兼容旧语义）。
    /// </summary>
    public void RecalculateScope(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            RecalculateAll();
            return;
        }

        Recalculate(GetLayoutCandidates(scope));
    }

    /// <summary>
    /// 重算唯一实现：候选集同时决定「置脏」「清 ContainerSize」两个动作，
    /// 二者由同一个 <see cref="HashSet{T}"/> 承载 —— 不存在「清掉了尺寸却没人补算」的调用形态
    /// （<see cref="DropContainerSize"/> 只接受重算集合，无法再传入「全部」谓词）。
    /// </summary>
    private void Recalculate(IEnumerable<Entity> candidates)
    {
        var recalcSet = new HashSet<Entity>(candidates);
        MarkPendingForRecalculate(recalcSet);
        // 本集合容器清 ContainerSize，强制按新基准重算（中间容器尺寸不作为跨 scope 的独立真源）。
        DropContainerSize(recalcSet);
        Update();
    }

    /// <summary>
    /// 置脏：撤 LayoutApplied、补 PendingLayout（已存在则不重复加）。
    /// 对重算集合内所有实体无条件补 Pending —— 保证后续必然进入 <see cref="Update"/> 计算，
    /// 与 <see cref="DropContainerSize"/> 的清尺寸范围严格对应。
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
    /// 仅清「重算集合内且有父实体」的 ContainerSize；集合由调用方的候选集唯一决定。
    /// </summary>
    private void DropContainerSize(IReadOnlyCollection<Entity> recalcSet)
    {
        foreach (var entity in _entityManager.GetEntities<ContainerSizeComponent>())
        {
            if (!recalcSet.Contains(entity))
                continue;

            if (!_entityManager.HasComponent<ParentEntityComponent>(entity))
                continue;

            _entityManager.RemoveComponent<ContainerSizeComponent>(entity);
        }
    }
}
