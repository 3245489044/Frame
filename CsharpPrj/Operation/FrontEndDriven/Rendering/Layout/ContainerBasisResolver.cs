#nullable enable

using System;
using System.Windows.Forms;
using ECS.Bridge;
using ECS.Core;
using FrontEndDriven.ECS.Components;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 子控件可达成区解析器（单一权威）：一律读 <see cref="ContainerSizeComponent"/> 的内容框。
/// <para>border/padding 的扣减只发生在 <see cref="LayoutComponentWriter.WriteContainer"/> 唯一写入点；
/// 本解析器不再读物理控件、不再按容器类型分支出第二套 inset 口径（原 TabControl 分支混用外框尺寸与客户区
/// inset，右/下漏扣 2×borderW）。</para>
/// <para>手建组件（只填外框，无内容框）走同一扣减函数 <see cref="LayoutComponentWriter.ResolveContentInset"/> 兜底。</para>
/// </summary>
public sealed class ContainerBasisResolver
{
    private readonly EntityManager _entityManager;
    private readonly ControlPool _controlPool;

    public ContainerBasisResolver(EntityManager entityManager, ControlPool controlPool)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _controlPool = controlPool ?? throw new ArgumentNullException(nameof(controlPool));
    }

    public static bool IsTabControlContainer(EntityManager em, Entity entity)
        => em.TryGetComponent<ControlTypeComponent>(entity, out var type)
           && string.Equals(type.Type, "tabcontrol", StringComparison.OrdinalIgnoreCase);

    /// <summary>解析父容器提供给子控件的内容框（全局 form 相对坐标）。</summary>
    /// <returns>父容器才有可达成区；父未就绪（无有效 ContainerSize）返回 false。</returns>
    public bool TryResolveChildArea(Entity parentEntity, out int left, out int top, out int width, out int height)
    {
        left = 0; top = 0; width = 0; height = 0;

        if (!_entityManager.TryGetComponent<ContainerSizeComponent>(parentEntity, out var parent) || !parent.IsValid)
            return false;

        if (parent.HasContentBox)
        {
            left = parent.ContentLeft;
            top = parent.ContentTop;
            width = parent.ContentWidth;
            height = parent.ContentHeight;
            return true;
        }

        // 兜底：手建组件未填内容框 → 同一扣减函数从外框算一次（不复制 inset 口径）。
        LayoutComponentWriter.ResolveContentInset(_controlPool.GetControl(parentEntity),
            out var insetLeft, out var insetTop, out var insetRight, out var insetBottom);

        left = parent.Left + insetLeft;
        top = parent.Top + insetTop;
        width = Math.Max(0, parent.Width - insetLeft - insetRight);
        height = Math.Max(0, parent.Height - insetTop - insetBottom);
        return true;
    }
}
