#nullable enable

using System;
using System.Windows.Forms;
using Common.Diagnostics;
using ECS.Bridge;
using ECS.Core;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.WinForms.Paint;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 布局组件唯一写入点（三盒语义的单一扣减层）。
/// <para>每个结果载体只允许经本类写入：<see cref="ComputedLayoutComponent"/> / <see cref="ContainerSizeComponent"/> /
/// <see cref="HostBasisComponent"/> 的 <c>AddOrSetComponent</c> 各恰一处。</para>
/// <para>border+padding 的扣减只发生在 <see cref="ResolveContentInset"/>，且只由 <see cref="WriteContainer"/> 消费——
/// 其余环节一律读 <see cref="ContainerSizeComponent"/> 的内框/内容框，不再二次扣。</para>
/// </summary>
internal static class LayoutComponentWriter
{
    /// <summary>实体当前物理控件（未注册/已释放 ⇒ null）；扣减的唯一物理来源。</summary>
    internal static Control? ControlOf(Entity entity)
        => AppServiceProvider.Resolve<ControlPool>()?.GetControl(entity) is { IsDisposed: false } control
            ? control
            : null;

    /// <summary>外框 → 内框：只扣非客户区边框（<c>Width−ClientSize</c>，与尺寸无关，故不读滞后快照）。</summary>
    internal static void ResolveFrameInset(Control? control, out int left, out int top, out int right, out int bottom)
    {
        left = 0;
        top = 0;
        right = 0;
        bottom = 0;

        if (control is null || control.IsDisposed)
            return;

        var borderWidth = Math.Max(0, control.Width - control.ClientSize.Width);
        var borderHeight = Math.Max(0, control.Height - control.ClientSize.Height);
        left = borderWidth / 2;
        right = borderWidth - left;
        top = borderHeight / 2;
        bottom = borderHeight - top;
    }

    /// <summary>
    /// 外框 → 内容框的唯一扣减（声明真源优先，SEM2）：
    /// 存在 <see cref="LayoutContentInsetComponent"/> ⇒ 以声明值为真源，物理读数只做校验（偏差 &gt;1 px 落诊断）；
    /// 不存在 ⇒ 逐值回退物理读数（与历史口径一致）。
    /// </summary>
    internal static void ResolveContentInset(
        EntityManager entityManager, Entity entity, Control? control,
        out int left, out int top, out int right, out int bottom)
    {
        if (entityManager.TryGetComponent<LayoutContentInsetComponent>(entity, out var declared))
        {
            left = Math.Max(0, declared.Left);
            top = Math.Max(0, declared.Top);
            right = Math.Max(0, declared.Right);
            bottom = Math.Max(0, declared.Bottom);
            ValidateDeclaredInset(entity, control, left, top, right, bottom);
            return;
        }

        ResolveContentInset(control, out left, out top, out right, out bottom);
    }

    /// <summary>物理读数只做校验：与声明值偏差 &gt;1 px 时落一条诊断（不改变布局输入）。</summary>
    private static void ValidateDeclaredInset(
        Entity entity, Control? control, int declaredLeft, int declaredTop, int declaredRight, int declaredBottom)
    {
        ResolveContentInset(control, out var physicalLeft, out var physicalTop, out var physicalRight, out var physicalBottom);
        if (Math.Abs(declaredLeft - physicalLeft) <= 1
            && Math.Abs(declaredTop - physicalTop) <= 1
            && Math.Abs(declaredRight - physicalRight) <= 1
            && Math.Abs(declaredBottom - physicalBottom) <= 1)
        {
            return;
        }

        if (!LogEmissionGate.ShouldEmit($"fde:LayoutContract_content_inset_mismatch|{entity.Id}", 60000))
            return;

        FrontEndDrivenLog.Log("LayoutContract_content_inset_mismatch", new
        {
            entity = control?.Name ?? "<unnamed>",
            declared = $"{declaredLeft},{declaredTop},{declaredRight},{declaredBottom}",
            physical = $"{physicalLeft},{physicalTop},{physicalRight},{physicalBottom}",
            note = "声明式 inset 为布局真源，物理仅校验",
        });
    }

    /// <summary>
    /// 外框 → 内容框的唯一扣减：非客户区边框 + 内容内衬
    /// （TabControl 取 <c>DisplayRectangle</c> 偏移，其余取 <c>Padding</c>）。
    /// <para>无物理控件 ⇒ 全 0（内容框 = 外框），与历史「取不到 inset 就回退父区」一致。</para>
    /// </summary>
    internal static void ResolveContentInset(Control? control, out int left, out int top, out int right, out int bottom)
    {
        ResolveFrameInset(control, out left, out top, out right, out bottom);
        if (control is null || control.IsDisposed)
            return;

        if (control is TabControl tab && tab.IsHandleCreated)
        {
            var display = tab.DisplayRectangle;
            left += Math.Max(0, display.Left);
            top += Math.Max(0, display.Top);
            right += Math.Max(0, tab.ClientSize.Width - display.Right);
            bottom += Math.Max(0, tab.ClientSize.Height - display.Bottom);
            return;
        }

        var padding = control.Padding;
        // 装饰内衬与 Padding 同点扣减：装饰边界是布局的唯一输入。
        // 换算定义域 = (material, scale)，公式单源 = SurfaceFaceGeometry.ComputeInsetPx（本处只解析材质，不另算）。
        var decoration = SurfaceDecorMetrics.LayoutInsetPx(control);
        left += padding.Left + decoration;
        top += padding.Top + decoration;
        right += padding.Right + decoration;
        bottom += padding.Bottom + decoration;
    }

    /// <summary>ComputedLayout 唯一写入点（布局结算真源；尺寸回流同点写入）。</summary>
    internal static bool WriteComputed(EntityManager entityManager, Entity entity, in ComputedLayoutComponent value)
    {
        if (entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var current)
            && current.Left == value.Left && current.Top == value.Top
            && current.Width == value.Width && current.Height == value.Height
            && current.ParentWidth == value.ParentWidth && current.ParentHeight == value.ParentHeight
            && current.Generation == value.Generation)
        {
            return false;
        }

        entityManager.AddOrSetComponent(entity, value);
        return true;
    }

    /// <summary>ContainerSize 唯一写入点：入参为外框，内框/内容框在此一次算全。</summary>
    internal static bool WriteContainer(EntityManager entityManager, Entity entity, int left, int top, int width, int height)
    {
        var control = ControlOf(entity);
        ResolveFrameInset(control, out var frameLeft, out var frameTop, out var frameRight, out var frameBottom);
        ResolveContentInset(entityManager, entity, control,
            out var contentLeft, out var contentTop, out var contentRight, out var contentBottom);

        var value = new ContainerSizeComponent
        {
            Left = left,
            Top = top,
            Width = width,
            Height = height,
            ClientLeft = left + frameLeft,
            ClientTop = top + frameTop,
            ClientWidth = Math.Max(0, width - frameLeft - frameRight),
            ClientHeight = Math.Max(0, height - frameTop - frameBottom),
            ContentLeft = left + contentLeft,
            ContentTop = top + contentTop,
            ContentWidth = Math.Max(0, width - contentLeft - contentRight),
            ContentHeight = Math.Max(0, height - contentTop - contentBottom)
        };

        if (entityManager.TryGetComponent<ContainerSizeComponent>(entity, out var current)
            && current.Left == value.Left && current.Top == value.Top
            && current.Width == value.Width && current.Height == value.Height
            && current.ClientLeft == value.ClientLeft && current.ClientTop == value.ClientTop
            && current.ClientWidth == value.ClientWidth && current.ClientHeight == value.ClientHeight
            && current.ContentLeft == value.ContentLeft && current.ContentTop == value.ContentTop
            && current.ContentWidth == value.ContentWidth && current.ContentHeight == value.ContentHeight)
        {
            return false;
        }

        entityManager.AddOrSetComponent(entity, value);
        return true;
    }

    /// <summary>HostBasis 唯一写入点（scope 布局基准）。</summary>
    internal static bool WriteHostBasis(EntityManager entityManager, Entity entity, in HostBasisComponent value)
    {
        if (entityManager.TryGetComponent<HostBasisComponent>(entity, out var current)
            && current.Left == value.Left && current.Top == value.Top
            && current.Width == value.Width && current.Height == value.Height
            && string.Equals(current.BasisSource, value.BasisSource, StringComparison.Ordinal))
        {
            return false;
        }

        entityManager.AddOrSetComponent(entity, value);
        return true;
    }

    /// <summary>叶控件固有高度唯一写入点（物理外框回灌；只回流高度）。</summary>
    internal static bool WriteIntrinsicHeight(EntityManager entityManager, Entity entity, int heightPx)
    {
        if (entityManager.TryGetComponent<LayoutIntrinsicHeightComponent>(entity, out var current)
            && current.HeightPx == heightPx)
        {
            return false;
        }

        entityManager.AddOrSetComponent(entity, new LayoutIntrinsicHeightComponent { HeightPx = heightPx });
        return true;
    }
}
