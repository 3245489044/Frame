#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using ECS.Core;
using ECS.Components;
using FrontEndDriven.ECS.Components;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Frameworks.LayoutKernel.Geometry;
// cross-ref: Modules.Frameworks.LayoutKernel.Solving.LayoutDirtyTracker<TNode>
// 本文件只承载「ECS 字段 → 失效输入指纹」这一平台事实；脏块构建/传播算法唯一实现在内核（正交，非副本）。
using Modules.Frameworks.LayoutKernel.Solving;
using TConfig.ECS;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>单次布局工作的度量（诊断/取证：脏块大小、趟数、枚举扫描量、是否收敛）。</summary>
internal readonly record struct LayoutWorkStats(
    int DirtyEntities,
    int Passes,
    bool Converged,
    int RemainingPending,
    int ReconcileScans,
    int ComputeAttempts,
    int ReportScans)
{
    internal static readonly LayoutWorkStats Empty = new(0, 0, true, 0, 0, 0, 0);
}

/// <summary>
/// 声明输入指纹（失效定义的 FED 侧唯一实现）：比例/像素/分割比/意图/父实体/父级 Stack 规则/scope。
/// <para>脏块构建与传播算法已上提内核 <c>Solving.LayoutDirtyTracker&lt;TNode&gt;</c>；
/// 此处只保留「哪些 ECS 字段构成失效输入」这一结构事实，经 <see cref="ILayoutModel{TNode}.TryGetInputs"/> 的输入快照供内核调用。</para>
/// </summary>
internal static class LayoutDirtyTracker
{
    private const long FnvOffset = 1469598103934665603L;
    private const long FnvPrime = 1099511628211L;

    internal static long ComputeInputHash(EntityManager entityManager, Entity entity)
    {
        unchecked
        {
            long h = FnvOffset;

            if (entityManager.TryGetComponent<ScopeComponent>(entity, out var scope) && scope.Scope != null)
            {
                foreach (char c in scope.Scope)
                    h = (h ^ c) * FnvPrime;
            }

            if (entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parent))
            {
                h = (h ^ parent.ParentEntity.Id) * FnvPrime;
                h = (h ^ parent.ParentEntity.Version) * FnvPrime;

                // 父级排布规则（LY2/LY4）：规则或密度档变化必须让全部子项失效（否则"切档没反应"）。
                if (parent.ParentEntity.IsValid
                    && entityManager.TryGetComponent<LayoutStackComponent>(parent.ParentEntity, out var stackRule))
                {
                    h = (h ^ (int)stackRule.Axis) * FnvPrime;
                    h = (h ^ stackRule.GapStep) * FnvPrime;
                    h = (h ^ (int)stackRule.Align) * FnvPrime;
                    h = (h ^ (int)stackRule.Justify) * FnvPrime;
                    h = (h ^ (int)stackRule.Density) * FnvPrime;
                }
            }

            if (entityManager.TryGetComponent<ProportionalLayoutComponent>(entity, out var prop))
            {
                h = (h ^ BitConverter.SingleToInt32Bits(prop.Left)) * FnvPrime;
                h = (h ^ BitConverter.SingleToInt32Bits(prop.Top)) * FnvPrime;
                h = (h ^ BitConverter.SingleToInt32Bits(prop.Width)) * FnvPrime;
                h = (h ^ BitConverter.SingleToInt32Bits(prop.Height)) * FnvPrime;
                h = (h ^ prop.MinWidthDip) * FnvPrime;
                h = (h ^ prop.MinHeightDip) * FnvPrime;
                h = (h ^ prop.ShrinkPriority) * FnvPrime;
                h = (h ^ prop.GrowPriority) * FnvPrime;
            }

            if (entityManager.TryGetComponent<PixelLayoutComponent>(entity, out var pixel))
            {
                h = (h ^ pixel.Left) * FnvPrime;
                h = (h ^ pixel.Top) * FnvPrime;
                h = (h ^ pixel.Width) * FnvPrime;
                h = (h ^ pixel.Height) * FnvPrime;
                h = (h ^ pixel.Unit) * FnvPrime;
                h = (h ^ (pixel.IsFixed ? 1 : 0)) * FnvPrime;
            }

            if (entityManager.TryGetComponent<SplitterRatioComponent>(entity, out var ratio))
                h = (h ^ BitConverter.DoubleToInt64Bits(ratio.Ratio)) * FnvPrime;

            if (entityManager.TryGetComponent<LayoutIntentComponent>(entity, out var intent))
            {
                h = MixString(h, intent.Intent);
                h = MixString(h, intent.Dock);
                h = MixString(h, intent.Anchor);
            }

            if (entityManager.HasComponent<SplitterPanelComponent>(entity))
                h = (h ^ 1) * FnvPrime;

            return h;
        }
    }

    private static long MixString(long hash, string? value)
    {
        unchecked
        {
            if (string.IsNullOrEmpty(value))
                return (hash ^ int.MinValue) * FnvPrime;

            foreach (char c in value)
                hash = (hash ^ c) * FnvPrime;
            return hash;
        }
    }
}

/// <summary>
/// ECS → 内核布局模型端口适配：成员集合来自 <see cref="LayoutCandidateIndex"/>，
/// 输入快照（父基准 / DPI / 固有高 / 基准戳）来自 <see cref="LayoutBasisReader"/>，
/// 声明输入指纹来自 <see cref="LayoutDirtyTracker.ComputeInputHash"/>。
/// <para>映射必须无副作用（内核脏判定会重复调用）；平台读取只发生在本侧，内核只收值对象。</para>
/// </summary>
internal sealed class LayoutEntityModel : ILayoutModel<Entity>, ILayoutDpiSensitivity<Entity>
{
    private readonly EntityManager _entityManager;
    private readonly LayoutCandidateIndex _index;
    private readonly LayoutBasisReader _basis;

    internal LayoutEntityModel(EntityManager entityManager, LayoutCandidateIndex index, LayoutBasisReader basis)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _basis = basis ?? throw new ArgumentNullException(nameof(basis));
    }

    public IReadOnlyList<Entity> CandidatesInScope(string scope) => _index.CandidatesInScope(scope);

    public IReadOnlyList<Entity> ChildrenOf(Entity parent) => _index.ChildrenOf(parent);

    public IReadOnlyList<Entity> SplittersInScope(string scope) => _index.SplittersInScope(scope);

    public bool IsPending(Entity node) => _entityManager.HasComponent<PendingLayoutComponent>(node);

    public bool TryGetParent(Entity node, out Entity parent)
    {
        if (_entityManager.TryGetComponent<ParentEntityComponent>(node, out var parentComp)
            && parentComp.ParentEntity.IsValid)
        {
            parent = parentComp.ParentEntity;
            return true;
        }

        parent = Entity.Invalid;
        return false;
    }

    public bool TryGetInputs(Entity node, out LayoutInputs inputs)
    {
        inputs = default;

        // 基准不可解析 = 无法比对 → 由内核按「脏」处理（与上提前口径一致）。
        if (!_basis.TryGetParentContainerSize(node,
            out var parentLeft, out var parentTop, out var parentWidth, out var parentHeight))
        {
            return false;
        }

        inputs = BuildInputs(node, parentLeft, parentTop, parentWidth, parentHeight);
        return true;
    }

    /// <summary>
    /// 用已解析的父基准组装输入快照（结算侧与判脏侧共用同一映射，避免两套「父矩形→输入」口径）。
    /// <para>指纹在此只算一次：内核判定与结算成功写戳共用（经 <see cref="LayoutInputs.InputHash"/> 回传）。</para>
    /// </summary>
    internal LayoutInputs BuildInputs(
        Entity node, int parentLeft, int parentTop, int parentWidth, int parentHeight,
        LayoutBasisStamp? stamp = null)
    {
        int intrinsicHeightPx = _entityManager.TryGetComponent<LayoutIntrinsicHeightComponent>(node, out var intrinsic)
            && intrinsic.HeightPx > 0
                ? intrinsic.HeightPx
                : 0;

        var constraints = BuildConstraints(node);
        int dpi = _basis.ResolveDpi(node: node, useParentFallback: false);
        if (dpi <= 0 && (constraints.IsFixedPixels || IsDpiSensitive(node)))
            dpi = _basis.ResolveDpi(node: node);

        return new LayoutInputs(
            constraints,
            new LayoutRect(parentLeft, parentTop, parentWidth, parentHeight),
            dpi,
            intrinsicHeightPx,
            stamp ?? ReadStamp(node),
            LayoutDirtyTracker.ComputeInputHash(_entityManager, node));
    }

    /// <summary>
    /// 非固定像素节点是否实际消费 DPI（保守最小集合）：
    /// 自身声明 MinWidthDip/MinHeightDip；或所属 Stack 会把 DIP 间距与子项 DIP 最小宽换算为像素。
    /// <para>无声明最小宽的非空文本 Label/ButtonBase 还会经 <see cref="LayoutTextMinWidth"/> 测量文本；
    /// 有物理控件时按实际类型与 Text 判定，控件未建立时按 Label/Button/LinkLabel 声明类型保守回退。
    /// 文本/字体运行期变化仍由既有 Pending/声明变更链负责；其他控件不进入该文本算法。</para>
    /// </summary>
    public bool IsDpiSensitive(Entity node)
    {
        // 分割面板走 SplitterLayoutSolver，比例/栏宽均为物理 px，自身不消费 DIP；
        // 分割容器的内容最小宽探测会把 DIP/文本下界换算成 px，需保留 DPI 失效。
        if (_entityManager.HasComponent<SplitterPanelComponent>(node))
            return false;
        if (_entityManager.HasComponent<SplitterRatioComponent>(node))
            return true;
        if (!IsAllocationMember(node))
            return false;

        if (HasOwnDpiConstraint(node))
            return true;

        // 行带/Stack 的 DPI 是组输入（成员物理读数取最大值）。组内任一项有声明/文本/Stack DIP 依赖时，
        // 全部参与分配的比例成员都必须比较同一个有效 DPI，否则最大 DPI 转移到另一成员时会漏脏。
        if (_entityManager.TryGetComponent<ParentEntityComponent>(node, out var link)
            && link.ParentEntity.IsValid)
        {
            var siblings = _index.ChildrenOf(link.ParentEntity);
            foreach (var sibling in siblings)
            {
                if (IsAllocationMember(sibling) && HasOwnDpiConstraint(sibling))
                    return true;
            }
        }

        return false;
    }

    /// <summary>与 ReconcileMinAllocations 完全相同的行带/Stack 成员门槛，排除原生 dock/anchor 与分割面板。</summary>
    private bool IsAllocationMember(Entity node)
        => _entityManager.HasComponent<ProportionalLayoutComponent>(node)
           && !_entityManager.HasComponent<SplitterPanelComponent>(node)
           && !_entityManager.HasComponent<LayoutIntentComponent>(node)
           && !LayoutQuery.IsNativeIntent(_entityManager, node);

    /// <summary>节点自身是否把 DPI 引入求解；不包含兄弟组的传导。</summary>
    private bool HasOwnDpiConstraint(Entity node)
    {
        if (_entityManager.TryGetComponent<ProportionalLayoutComponent>(node, out var prop)
            && (prop.MinWidthDip > 0 || prop.MinHeightDip > 0))
        {
            return true;
        }

        if (IsTextMinWidthCandidate(node))
            return true;

        // Stack 只接管比例子项；纯 dock=Fill 节点不经过 Stack 的 DIP 间距/约束映射。
        return _entityManager.HasComponent<ProportionalLayoutComponent>(node)
            && _entityManager.TryGetComponent<ParentEntityComponent>(node, out var parentComp)
            && parentComp.ParentEntity.IsValid
            && _entityManager.HasComponent<LayoutStackComponent>(parentComp.ParentEntity);
    }

    private bool IsTextMinWidthCandidate(Entity node)
    {
        // 有物理控件时与 LayoutTextMinWidth 的实际门槛保持一致：Label/ButtonBase 且文本非空。
        // 控件尚未建立时无法读 Text，按声明类型保守处理，避免挂载后首次 DPI 变化漏失效。
        var control = _basis.TryGetControl(node);
        if (control != null)
        {
            return control is (Label or ButtonBase)
                && !string.IsNullOrWhiteSpace(control.Text);
        }

        return _entityManager.TryGetComponent<ControlTypeComponent>(node, out var type)
               && (string.Equals(type.Type, "label", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(type.Type, "button", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(type.Type, "linklabel", StringComparison.OrdinalIgnoreCase));
    }

    private LayoutBasisStamp ReadStamp(Entity node)
        => _entityManager.TryGetComponent<LayoutBasisStampComponent>(node, out var existing)
            ? new LayoutBasisStamp(
                existing.ParentLeft, existing.ParentTop, existing.ParentWidth, existing.ParentHeight,
                existing.DeviceDpi, existing.InputHash)
            : LayoutBasisStamp.None;

    private LayoutConstraints BuildConstraints(Entity node)
    {
        float left = 0, top = 0, width = 0, height = 0;
        int minWidthDip = 0, minHeightDip = 0, shrinkPriority = 0;
        if (_entityManager.TryGetComponent<ProportionalLayoutComponent>(node, out var prop))
        {
            left = prop.Left;
            top = prop.Top;
            width = prop.Width;
            height = prop.Height;
            minWidthDip = prop.MinWidthDip;
            minHeightDip = prop.MinHeightDip;
            shrinkPriority = prop.ShrinkPriority;
        }

        int pixelLeft = 0, pixelTop = 0, pixelWidth = 0, pixelHeight = 0;
        bool isFixed = false, fixedIsPixelUnit = false;
        if (_entityManager.TryGetComponent<PixelLayoutComponent>(node, out var pixel))
        {
            pixelLeft = pixel.Left;
            pixelTop = pixel.Top;
            pixelWidth = pixel.Width;
            pixelHeight = pixel.Height;
            isFixed = pixel.IsFixed;
            fixedIsPixelUnit = pixel.Unit == 1;
        }

        var dock = DockMode.None;
        bool nativeHandled = false;
        if (!isFixed && _entityManager.TryGetComponent<LayoutIntentComponent>(node, out var intent))
        {
            dock = MapDock(intent.Dock);
            // 非 Fill 的 dock 由原生排布接管，不参与像素结算（Fill 由内核按父内容区结算）。
            nativeHandled = LayoutQuery.IsDockIntent(_entityManager, node) && dock != DockMode.Fill;
        }

        return new LayoutConstraints(
            left, top, width, height,
            minWidthDip, minHeightDip, shrinkPriority,
            isFixed, fixedIsPixelUnit,
            pixelLeft, pixelTop, pixelWidth, pixelHeight,
            dock, nativeHandled);
    }

    private static DockMode MapDock(string? dock)
    {
        if (string.Equals(dock, "Fill", StringComparison.OrdinalIgnoreCase))
            return DockMode.Fill;
        if (string.Equals(dock, "Top", StringComparison.OrdinalIgnoreCase))
            return DockMode.Top;
        if (string.Equals(dock, "Bottom", StringComparison.OrdinalIgnoreCase))
            return DockMode.Bottom;
        if (string.Equals(dock, "Left", StringComparison.OrdinalIgnoreCase))
            return DockMode.Left;
        if (string.Equals(dock, "Right", StringComparison.OrdinalIgnoreCase))
            return DockMode.Right;

        return DockMode.None;
    }
}
