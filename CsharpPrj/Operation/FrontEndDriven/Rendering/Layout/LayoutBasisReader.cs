using System;
using System.Collections.Generic;
using System.Windows.Forms;
using ECS.Bridge;
using ECS.Components;
using ECS.Core;
using FrontEndDriven.ECS.Components;
using FrameworkAbstractions.ComponentRegistry;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>自身基准来源（契约①取证）：root 的基准必须来自物理宿主。</summary>
internal enum LayoutSelfBasisSource
{
    /// <summary>无可用基准。</summary>
    None,

    /// <summary>物理宿主基准（HostBasisComponent，HostBasisSystem 从宿主控件决议）。</summary>
    PhysicalHost,

    /// <summary>声明值兜底（ContainerSizeComponent，配置尺寸）——生产几何入口视为违规。</summary>
    DeclaredFallback
}

/// <summary>
/// 布局基准解析（布局层自身）：父容器可达成显示区、root 自身基准、物理控件 DPI。
/// <para>基准解析器与控件池由构造注入；缺省时逐级回退（父 ContainerSize 单跳 → 96 DPI），与历史口径一致。</para>
/// </summary>
internal sealed class LayoutBasisReader
{
    private readonly EntityManager _entityManager;
    private readonly ContainerBasisResolver? _basisResolver;
    private readonly ControlPool? _controlPool;

    internal LayoutBasisReader(
        EntityManager entityManager,
        ContainerBasisResolver? basisResolver,
        ControlPool? controlPool)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _basisResolver = basisResolver;
        _controlPool = controlPool;
    }

    /// <summary>实体当前物理控件（未注册/已释放 ⇒ null）。</summary>
    internal Control? TryGetControl(Entity entity)
    {
        var pool = _controlPool ?? AppServiceProvider.Resolve<ControlPool>();
        return pool?.GetControl(entity) is { IsDisposed: false } control ? control : null;
    }

    /// <summary>物理控件 DPI（真源）；取不到返回 0，由调用方回退父控件 / 96。</summary>
    internal int ResolveDeviceDpi(Entity entity) => TryGetControl(entity)?.DeviceDpi ?? 0;

    /// <summary>
    /// 布局 DPI 回退的唯一实现：单节点/组成员物理读数取最大值 → 显式 parent → 首成员（或 node）的 ParentEntity
    /// → 可选 96 DIP 定义基准。
    /// <para>行带、Stack、分割器校验、输入快照与单节点结算共用。96 仅用于非强制分配/校验路径；
    /// 固定像素及比例最小宽的「真实设备 DPI 未知」路径必须保持 0，由 LayoutSystem 的契约/下一趟逻辑裁决。</para>
    /// </summary>
    internal int ResolveDpi(
        Entity? node = null,
        IReadOnlyList<Entity>? members = null,
        Entity? parent = null,
        bool useReferenceFallback = false,
        bool useParentFallback = true)
    {
        int dpi = 0;
        if (node is { IsValid: true } single)
            dpi = Math.Max(dpi, ResolveDeviceDpi(single));

        if (members != null)
        {
            foreach (var member in members)
                dpi = Math.Max(dpi, ResolveDeviceDpi(member));
        }

        if (useParentFallback && dpi <= 0 && parent is { IsValid: true } explicitParent)
            dpi = ResolveDeviceDpi(explicitParent);

        if (useParentFallback && dpi <= 0)
        {
            var childForParent = node ?? (members is { Count: > 0 } ? members[0] : null);
            if (childForParent is { IsValid: true } child
                && _entityManager.TryGetComponent<ParentEntityComponent>(child, out var parentComp)
                && parentComp.ParentEntity.IsValid)
            {
                dpi = ResolveDeviceDpi(parentComp.ParentEntity);
            }
        }

        if (dpi > 0)
            return dpi;
        return useReferenceFallback ? ProportionalLayoutPolicy.ReferenceDpi : 0;
    }

    internal bool TryGetParentContainerSize(Entity entity,
        out int parentLeft, out int parentTop, out int width, out int height)
        => TryGetParentContainerSize(entity, out parentLeft, out parentTop, out width, out height,
            out _);

    internal bool TryGetParentContainerSize(Entity entity,
        out int parentLeft, out int parentTop, out int width, out int height,
        out LayoutSelfBasisSource selfBasisSource)
    {
        parentLeft = 0;
        parentTop = 0;
        width = 0;
        height = 0;
        selfBasisSource = LayoutSelfBasisSource.None;

        // root 实体（树根，无 ParentEntityComponent）无法沿父链取基准——以自身 HostBasisComponent
        // （宿主基准，HostBasisSystem 决议）优先、ContainerSizeComponent（配置基准）兜底作为布局基准，
        // 使 root 获得 ComputedLayoutComponent（修复 root 物理控件停在 WinForms 默认 200x100、
        // 整棵渲染树被父边界裁剪到左上角 200x100 的断链：布局基准就绪 → 快照携带尺寸 → ApplyProperties 投影）。
        // 非 root 实体无 ParentEntityComponent 且无自身容器基准时行为不变（返回 false，保持 Pending）。
        if (!_entityManager.TryGetComponent<ParentEntityComponent>(entity, out _))
        {
            return TryResolveSelfBasis(entity, out parentLeft, out parentTop, out width, out height,
                out selfBasisSource);
        }

        // root 之外的实体：父容器可达成显示区一律经 ContainerBasisResolver（单一权威）解析——
        // 普通容器直通父 ContainerSize，TabControl 自动扣页签条+边框 inset，消除手写父链多跳遍历重复。
        if (!_entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentComp)
            || !parentComp.ParentEntity.IsValid)
        {
            return false;
        }

        var parentEntity = parentComp.ParentEntity;

        // 单一父矩形：父实体已结算的 ComputedLayout 是本趟真值（LayoutSystem 自己写的），
        // ContainerSize 可能停留在上一轮（198 vs 真实 643），只作父未结算时的兜底。
        // 分配侧与定位侧都经本函数读同一基准，消除同一面板内多套父宽。
        if (_entityManager.TryGetComponent<ComputedLayoutComponent>(parentEntity, out var parentLayout)
            && parentLayout.Width > 0 && parentLayout.Height > 0)
        {
            // 兄弟可达成区 = 父内容框：扣减仍只经 LayoutComponentWriter 的唯一扣减层取一次
            // （声明式 inset 优先，无声明时逐值回退物理读数）。
            LayoutComponentWriter.ResolveContentInset(_entityManager, parentEntity, TryGetControl(parentEntity),
                out var insetLeft, out var insetTop, out var insetRight, out var insetBottom);

            parentLeft = parentLayout.Left + insetLeft;
            parentTop = parentLayout.Top + insetTop;
            width = Math.Max(0, parentLayout.Width - insetLeft - insetRight);
            height = Math.Max(0, parentLayout.Height - insetTop - insetBottom);
            return true;
        }

        if (_basisResolver != null)
        {
            return _basisResolver.TryResolveChildArea(parentEntity, out parentLeft, out parentTop, out width, out height);
        }

        // 无 resolver（测试态单参构造）：退化为父容器内容框单跳直读，保持旧语义。
        if (_entityManager.TryGetComponent<ContainerSizeComponent>(parentEntity, out var containerSize) && containerSize.IsValid)
        {
            parentLeft = containerSize.HasContentBox ? containerSize.ContentLeft : containerSize.Left;
            parentTop = containerSize.HasContentBox ? containerSize.ContentTop : containerSize.Top;
            width = containerSize.HasContentBox ? containerSize.ContentWidth : containerSize.Width;
            height = containerSize.HasContentBox ? containerSize.ContentHeight : containerSize.Height;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 物理父控件的子级内容区（父客户区相对坐标 + 可用尺寸），供尚未完成 ECS 父基准结算的写回入口兜底。
    /// <para>扣减仍只经 <see cref="LayoutComponentWriter.ResolveContentInset"/>：内容原点减去非客户区边框，
    /// 得到与 WinForms <see cref="Control.Bounds"/> 相同的「相对父客户区」口径。本方法只暴露既有扣减算法，
    /// 不改变 <see cref="TryGetParentContainerSize"/> 的任何现有分支。</para>
    /// </summary>
    internal static bool TryResolvePhysicalChildArea(
        EntityManager entityManager, Entity entity, Control? parent,
        out int originX, out int originY, out int width, out int height)
    {
        originX = 0;
        originY = 0;
        width = 0;
        height = 0;
        if (parent is null || parent.IsDisposed || parent.ClientSize.Width <= 0 || parent.ClientSize.Height <= 0)
            return false;

        LayoutComponentWriter.ResolveFrameInset(parent, out var frameLeft, out var frameTop, out var frameRight, out var frameBottom);
        if (entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentLink)
            && parentLink.ParentEntity.IsValid)
        {
            LayoutComponentWriter.ResolveContentInset(
                entityManager, parentLink.ParentEntity, parent,
                out var contentLeft, out var contentTop, out var contentRight, out var contentBottom);
            originX = contentLeft - frameLeft;
            originY = contentTop - frameTop;
            var right = contentRight - frameRight;
            var bottom = contentBottom - frameBottom;
            width = Math.Max(0, parent.ClientSize.Width - originX - right);
            height = Math.Max(0, parent.ClientSize.Height - originY - bottom);
            return true;
        }

        LayoutComponentWriter.ResolveContentInset(
            parent, out var physicalLeft, out var physicalTop, out var physicalRight, out var physicalBottom);
        originX = physicalLeft - frameLeft;
        originY = physicalTop - frameTop;
        var physicalRightInset = physicalRight - frameRight;
        var physicalBottomInset = physicalBottom - frameBottom;
        width = Math.Max(0, parent.ClientSize.Width - originX - physicalRightInset);
        height = Math.Max(0, parent.ClientSize.Height - originY - physicalBottomInset);
        return true;
    }

    /// <summary>root 自身基准（无 ECS 父）：HostBasisComponent 优先，ContainerSizeComponent 兜底。</summary>
    private bool TryResolveSelfBasis(Entity entity,
        out int left, out int top, out int width, out int height,
        out LayoutSelfBasisSource source)
    {
        left = 0; top = 0; width = 0; height = 0;
        source = LayoutSelfBasisSource.None;

        if (_entityManager.TryGetComponent<HostBasisComponent>(entity, out var selfBasis) && selfBasis.IsValid)
        {
            left = selfBasis.Left; top = selfBasis.Top; width = selfBasis.Width; height = selfBasis.Height;
            source = LayoutSelfBasisSource.PhysicalHost;
            return true;
        }

        if (_entityManager.TryGetComponent<ContainerSizeComponent>(entity, out var selfSize) && selfSize.IsValid)
        {
            left = selfSize.Left; top = selfSize.Top; width = selfSize.Width; height = selfSize.Height;
            source = LayoutSelfBasisSource.DeclaredFallback;
            return true;
        }

        return false;
    }
}
