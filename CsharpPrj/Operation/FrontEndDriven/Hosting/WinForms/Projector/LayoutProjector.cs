#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using ECS.Bridge;
using ECS.Core;
using FrontEndDriven.Abstractions;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.Shared.Utils;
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

    /// <summary>候选索引（成员唯一真源）：收敛循环内不再重复全局枚举与排序。</summary>
    private readonly LayoutCandidateIndex _index;

    // 首显回归取证 D4/D5（一次性）：每个 scope 只在前两次投影调用逐实体采样，避免逐帧刷屏。
    private readonly Dictionary<string, int> _diagProjectCalls = new(StringComparer.OrdinalIgnoreCase);

    // 同一几何/基准的 skipped 行只落一次：pass=2 的全量确认趟不再逐控件复读。
    private readonly HashSet<string> _skippedProjectLogged = new(StringComparer.OrdinalIgnoreCase);

    // 分割条同一结算签名只落一次：两遍投影不再各打一条同参行。
    private readonly HashSet<string> _splitterLogged = new(StringComparer.OrdinalIgnoreCase);

    private static string DisplayName(Control control)
        => string.IsNullOrEmpty(control.Name) ? "<unnamed>" : control.Name;

    /// <summary>最近一次投影度量（诊断/取证：遍数、目标数、实际变更数、是否收敛）。</summary>
    internal LayoutProjectionStats LastProjectionStats { get; private set; } = LayoutProjectionStats.Empty;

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
    }

    /// <summary>
    /// 对 scope 内比例/分割实体做 bounds-only 差异投影，返回实际变更实体数。
    /// R2·收敛循环：单次重排内部迭代至无变化——父先子后投影后，子 ToParentRelative 换算基准（父当前物理位置）
    /// 在下一遍已被校正，故首遍读取的旧父位置在后续遍被修正，彻底消除「第一次拉伸错、第二次才正常」的首遍收敛缺陷。
    /// </summary>
    public int ProjectScope(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
            return 0;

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

            // 收敛判据：本趟零产出即收敛；到上限仍有产出 = 未收敛（显式上报，不留给下一次投影）。
            for (; passes < LayoutConvergencePolicy.MaxProjectionPasses; passes++)
            {
                changedLastPass = ProjectScopeOnce(scope, call, passes + 1, diag, targets, splitters);
                totalChanged += changedLastPass;
                if (changedLastPass == 0)
                {
                    passes++;
                    converged = true;
                    break;
                }
            }

            LastProjectionStats = new LayoutProjectionStats(
                passes, targets.Count, splitters.Count, totalChanged, changedLastPass, converged);

            if (!converged)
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

    private int ProjectScopeOnce(
        string scope, int call, int pass, bool diag,
        IReadOnlyList<Entity> proportional, IReadOnlyList<Entity> splitters)
    {
        int changed = 0;

        int diagBudget = diag ? 40 : 0;

        foreach (var entity in proportional)
        {
            var control = GetControl(entity);
            if (control == null || control.IsDisposed)
                continue;
            if (!_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var cl))
                continue;

            // R1·纯 ECS 坐标换算：父相对 = cl(E) - cl(ECS父)。父原点取自 ECS 父实体 ComputedLayout
            //（SplitterPanel 实体自带 ComputedLayout，天然覆盖 splitter 面板语义；根实体父 = 宿主，原点 = root 的 HostBasisComponent.Left/Top）。
            // 不再读物理父链 → 投影结果由 ECS 唯一决定，确定性/幂等，首遍即正确（不依赖物理收敛）。
            var (originX, originY) = ResolveParentOrigin(entity);
            int relX = cl.Left - originX;
            int relY = cl.Top - originY;

            // Pillar A·收敛判定下沉 ECS：以「已投影 ECS bounds 标记」判定是否已就位，不再读物理当前值——
            // 消除「物理读回 → SetBounds → ResumeLayout 二次调整 → 物理≠ECS → 再写」的振荡环；
            // 已就位则零 SetBounds（无冗余、不扰动）。同 ECS 两次投影零写入（幂等）。
            if (IsProjected(entity, relX, relY, cl.Width, cl.Height))
            {
                if (diag && diagBudget-- > 0)
                {
                    var marker = _entityManager.TryGetComponent<ProjectedLayoutComponent>(entity, out var mp)
                        ? $"{mp.Left},{mp.Top},{mp.Width},{mp.Height}" : "<none>";
                    var physical = $"{control.Left},{control.Top},{control.Width},{control.Height}";
                    var skipKey = $"{scope}|{DisplayName(control)}|{relX},{relY},{cl.Width},{cl.Height}|{marker}|{physical}";
                    if (_skippedProjectLogged.Add(skipKey))
                    {
                        FrontEndDrivenLog.Log("LayoutFirstShow_project", new
                        {
                            scope,
                            call,
                            pass,
                            control = DisplayName(control),
                            ecs = $"{cl.Left},{cl.Top},{cl.Width},{cl.Height}",
                            rel = $"{relX},{relY},{cl.Width},{cl.Height}",
                            marker,
                            skipped = true,
                            physical,
                            relBasis = $"ecsParentOrigin={originX},{originY}",
                            ecsBasis = $"dpi={(_entityManager.TryGetComponent<LayoutBasisStampComponent>(entity, out var bs1) ? bs1.DeviceDpi : 0)}",
                            physicalBasis = $"dpi={control.DeviceDpi},parentClient={control.Parent?.ClientSize.Width}x{control.Parent?.ClientSize.Height}",
                        });
                    }
                }
                continue;
            }

            if (diag && diagBudget-- > 0)
            {
                FrontEndDrivenLog.Log("LayoutFirstShow_project", new
                {
                    scope,
                    call,
                    pass,
                    control = DisplayName(control),
                    ecs = $"{cl.Left},{cl.Top},{cl.Width},{cl.Height}",
                    rel = $"{relX},{relY},{cl.Width},{cl.Height}",
                    marker = _entityManager.TryGetComponent<ProjectedLayoutComponent>(entity, out var mp)
                        ? $"{mp.Left},{mp.Top},{mp.Width},{mp.Height}" : "<none>",
                    skipped = false,
                    physical = $"{control.Left},{control.Top},{control.Width},{control.Height}",
                    relBasis = $"ecsParentOrigin={originX},{originY}",
                    ecsBasis = $"dpi={(_entityManager.TryGetComponent<LayoutBasisStampComponent>(entity, out var bs2) ? bs2.DeviceDpi : 0)}",
                    physicalBasis = $"dpi={control.DeviceDpi},parentClient={control.Parent?.ClientSize.Width}x{control.Parent?.ClientSize.Height}",
                });
            }

            // Bounds 写入只经 PropertyApplier 内核（单一权威）：控件能力适配（如 TextBoxBase.AutoSize=false）
            // 与像素属性路径共用，杜绝「比例投影绕过适配 → 声明高度被原生回缩」。
            PropertyApplier.ApplyBounds(control, relX, relY, cl.Width, cl.Height, _adapter);
            MarkProjected(entity, relX, relY, cl.Width, cl.Height);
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
            int physicalWidth = _adapter.GetWidth(sc);
            int physicalHeight = _adapter.GetHeight(sc);
            if (physicalWidth != cl.Width || physicalHeight != cl.Height)
            {
                var (originX, originY) = ResolveParentOrigin(entity);
                int relX = cl.Left - originX;
                int relY = cl.Top - originY;
                PropertyApplier.ApplyBounds(sc, relX, relY, cl.Width, cl.Height, _adapter);
                MarkProjected(entity, relX, relY, cl.Width, cl.Height);
                changed++;
            }

            int distance = SplitterMath.Distance(ratio.Ratio, sc.Orientation, cl.Width, cl.Height);
            if (diag && diagBudget-- > 0)
            {
                // 首显回归取证 D5（一次性，Info 级）：分割条距离用什么基准结算，物理宽与 ECS 宽是否已收敛。
                var physicalDistance = _adapter.GetSplitterDistance(sc);
                var splitterKey = $"{scope}|{DisplayName(sc)}|{ratio.Ratio}|{cl.Width}x{cl.Height}|{physicalWidth}x{physicalHeight}|{distance}|{physicalDistance}";
                if (_splitterLogged.Add(splitterKey))
                {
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
            if (Math.Abs(_adapter.GetSplitterDistance(sc) - distance) <= 1)
                continue;

            _adapter.SetSplitterDistance(sc, distance);
            changed++;
        }

        return changed;
    }

    private Control? GetControl(Entity entity) => _controlPool.GetControl(entity) as Control;

    /// <summary>Pillar A·幂等判定：实体是否已投影到给定 ECS bounds（读 ProjectedLayoutComponent 标记，不读物理）。</summary>
    private bool IsProjected(Entity entity, int left, int top, int width, int height)
        => _entityManager.TryGetComponent<ProjectedLayoutComponent>(entity, out var p)
            && p.Left == left && p.Top == top && p.Width == width && p.Height == height;

    /// <summary>Pillar A·写入投影标记（SetBounds 后记录本次投影的 ECS bounds）。</summary>
    private void MarkProjected(Entity entity, int left, int top, int width, int height)
        => _entityManager.AddOrSetComponent(entity, new ProjectedLayoutComponent
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height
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
