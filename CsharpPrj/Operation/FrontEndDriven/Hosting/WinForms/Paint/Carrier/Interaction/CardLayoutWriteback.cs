#nullable enable

using System;
using System.Drawing;
using System.Windows.Forms;
using ECS.Bridge;
using ECS.Core;
using FrameworkAbstractions.ComponentRegistry;
using FrontEndDriven.ControlRender.Layout;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.ECS.Systems;
using MathematicalAlgorithms.Surface;
using TConfig.ECS;
using TConfig.ECS.Components;

namespace FrontEndDriven.WinForms.Paint.Carrier.Interaction;

/// <summary>
/// 落位写回 ECS 布局真源（引力驱动 UI 第三路 · B）。
/// <para><b>为什么必须写回</b>：物理 <see cref="Control.Bounds"/> 只是投影结果；fixed 卡的真源是
/// <see cref="PixelLayoutComponent"/>（DIP/px）→ <see cref="LayoutSystem"/> 算出
/// <see cref="ComputedLayoutComponent"/>（form 相对像素）→ <see cref="LayoutProjector"/> 写回物理。
/// 只改物理 Bounds 时，下一次 <c>RecalculateScope</c> 会按旧声明值重算 ⇒ 一 resize 就弹回原位。</para>
/// <para><b>写回范围</b>：只写"卡片自身"的分量，不动兄弟卡、不动分割比例；dock/anchor 卡由原生布局接管，明确不写。</para>
/// <para><b>一次性</b>：只在 <see cref="CardFlightLayer.EndFlight"/> 落位时调用一次，不在 tick 里反复写。</para>
/// </summary>
internal static class CardLayoutWriteback
{
    /// <summary>
    /// 把落点写回布局分量并触发一次重投影。
    /// </summary>
    /// <param name="card">卡片物理控件（落位后 <see cref="Control.Bounds"/> 已是目标值）。</param>
    /// <param name="boundsPx">目标矩形（**父级客户区物理像素**，与 <see cref="Control.Bounds"/> 同口径）。</param>
    /// <param name="dpi">宿主 DeviceDpi（DIP → 像素折算）。</param>
    /// <param name="detail">写回结果：<c>fixed-pixels</c>/<c>proportional</c>/失败原因（见规格失败矩阵）。</param>
    /// <returns>true = 已写入布局真源；false = 未写（调用方只记日志，不阻断物理落位）。</returns>
    internal static bool TryWrite(Control card, Rectangle boundsPx, int dpi, out string detail)
    {
        detail = "unknown";

        if (card is null || card.IsDisposed)
        {
            detail = "card-unavailable";
            return false;
        }

        var entityManager = AppServiceProvider.Resolve<EntityManager>();
        var controlPool = AppServiceProvider.Resolve<ControlPool>();
        if (entityManager is null || controlPool is null)
        {
            detail = "ecs-unavailable";
            return false;
        }

        var entity = ResolveEntity(controlPool, card);
        if (!entity.IsValid)
        {
            detail = "entity-not-found";
            return false;
        }

        // dock/anchor：由原生布局接管，写回会被下一次原生布局覆盖，且可能破坏锚定语义。
        if (LayoutQuery.IsNativeIntent(entityManager, entity))
        {
            detail = "native-intent";
            return false;
        }

        // 拖拽矩形相对物理父客户区；布局求解器的 Left/Top 相对父内容框。两者只差唯一扣减层给出的
        // 内容原点偏移（padding/装饰/页签边框），无 inset 时为 0，既有数值口径不变。
        var hasParentBasis = TryResolveParentContent(
            entityManager, card, entity, out var parentBasis);
        var contentX = hasParentBasis ? boundsPx.X - parentBasis.OriginX : boundsPx.X;
        var contentY = hasParentBasis ? boundsPx.Y - parentBasis.OriginY : boundsPx.Y;

        if (LayoutQuery.IsFixedPixels(entityManager, entity))
        {
            var pixel = entityManager.GetComponent<PixelLayoutComponent>(entity);
            if (pixel.Unit == 1)
            {
                pixel.Left = contentX;
                pixel.Top = contentY;
                pixel.Width = boundsPx.Width;
                pixel.Height = boundsPx.Height;
            }
            else
            {
                pixel.Left = SurfaceLocMath.PixelsToDipsRound(contentX, dpi);
                pixel.Top = SurfaceLocMath.PixelsToDipsRound(contentY, dpi);
                pixel.Width = SurfaceLocMath.PixelsToDipsRound(boundsPx.Width, dpi);
                pixel.Height = SurfaceLocMath.PixelsToDipsRound(boundsPx.Height, dpi);
            }

            entityManager.AddOrSetComponent(entity, pixel);
            detail = "fixed-pixels";
        }
        else if (entityManager.TryGetComponent<ProportionalLayoutComponent>(entity, out var proportional))
        {
            if (!hasParentBasis || parentBasis.Width <= 0 || parentBasis.Height <= 0)
            {
                detail = "no-parent-basis";
                return false;
            }

            proportional.Left = contentX / (float)parentBasis.Width;
            proportional.Top = contentY / (float)parentBasis.Height;
            proportional.Width = boundsPx.Width / (float)parentBasis.Width;
            proportional.Height = boundsPx.Height / (float)parentBasis.Height;
            entityManager.AddOrSetComponent(entity, proportional);
            detail = "proportional";
        }
        else
        {
            detail = "no-layout-source";
            return false;
        }

        // 一次重投影：优先走反应式布局子系统（与 resize 完全同一条链路）。
        var scope = entityManager.TryGetComponent<ScopeComponent>(entity, out var scopeComponent)
            ? scopeComponent.Scope
            : null;
        var hasScope = !string.IsNullOrWhiteSpace(scope);
        var subsystem = hasScope ? AppServiceProvider.Resolve<LayoutSubsystem>() : null;
        var layoutSystem = hasScope ? AppServiceProvider.Resolve<LayoutSystem>() : null;
        var projector = hasScope ? AppServiceProvider.Resolve<LayoutProjector>() : null;

        // 有布局系统时只写声明分量，ComputedLayout 由 LayoutSystem 唯一结算；禁止先手工覆盖再 Reflow，
        // 让同趟消费者读到约束求解前的临时值。无 scope / 无布局系统时才保留手工兜底。
        var layoutSystemWillRecalculate = hasScope && (subsystem is not null || layoutSystem is not null);
        if (!layoutSystemWillRecalculate)
        {
            WriteComputedFallback(entityManager, entity, boundsPx, hasParentBasis, parentBasis);
        }

        if (!hasScope)
        {
            detail += ":no-reproject";
            return true;
        }

        if (subsystem is not null)
        {
            subsystem.ReflowNow(scope!);
            return true;
        }

        // 兜底：直接跑"重算 + 投影"两步（测试环境与未注册子系统的宿主）。
        if (layoutSystem is null && projector is null)
        {
            detail += ":no-reproject";
            return true;
        }

        layoutSystem?.RecalculateScope(scope!);
        projector?.ProjectScope(scope!);
        // 兜底路径绕开了 LayoutReflowPortAdapter.Project（那里是闸门的唯一推进点），必须在此补推进：
        // 否则收敛报告闸门永远认为该 scope 未投影，报告只延后不产出（= 静默消失）。删掉此行即同一病灶复发。
        layoutSystem?.MarkProjected(scope!);
        // 兜底路径没有 Reflow 负责收尾：报告必须在此后置上报，否则该入口的收敛结论永不落日志。
        layoutSystem?.FlushConvergenceReport(scope!);
        return true;
    }

    /// <summary>
    /// 控件 → 实体：**引用校验优先**。实体专属控件就是当前 card 时才接受；名称索引只作候选，
    /// 同名覆盖或跨 scope 指向另一控件时不得写它的布局分量。
    /// </summary>
    internal static Entity ResolveEntityForRegression(ControlPool pool, Control card)
        => ResolveEntity(pool, card);

    private static Entity ResolveEntity(ControlPool pool, Control card)
    {
        if (!string.IsNullOrWhiteSpace(card.Name))
        {
            var byName = pool.GetEntity(card.Name);
            if (byName.IsValid && ReferenceEquals(pool.GetControl(byName), card))
                return byName;
        }

        foreach (var candidate in pool.GetAllEntities())
        {
            if (ReferenceEquals(pool.GetControl(candidate), card)) return candidate;
        }

        // 注意：Entity 是 struct 且 IsValid = Id>=0 && Version>=0，default(Entity)=(0,0) 会被判为"有效"，
        // 绝不能返回 default —— 否则"未注册"会静默走到 no-layout-source，失败分支永远不可达。
        return Entity.Invalid;
    }

    private readonly record struct ParentBasis(int OriginX, int OriginY, int Width, int Height);

    /// <summary>
    /// 父内容区（相对父客户区原点 + 可用尺寸）：优先本实体已结算的 ParentWidth/Height，
    /// 再经 <see cref="LayoutBasisReader"/> 的唯一内容扣减层取物理父基准。
    /// </summary>
    private static bool TryResolveParentContent(
        EntityManager entityManager, Control card, Entity entity, out ParentBasis basis)
    {
        var parent = card.Parent;
        var hasRecordedSize = entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var self)
            && self.ParentWidth > 0 && self.ParentHeight > 0;

        if (parent is not null
            && LayoutBasisReader.TryResolvePhysicalChildArea(
                entityManager, entity, parent, out var originX, out var originY, out var physicalWidth, out var physicalHeight))
        {
            // 已结算父尺寸与物理内容区同源；物理读数用于确定 inset 原点，记录值用于保持与 LayoutSystem 相同的分母。
            var width = hasRecordedSize ? self.ParentWidth : physicalWidth;
            var height = hasRecordedSize ? self.ParentHeight : physicalHeight;
            if (width > 0 && height > 0)
            {
                basis = new ParentBasis(originX, originY, width, height);
                return true;
            }
        }

        if (hasRecordedSize)
        {
            // 无物理父控件时只能沿用已结算分母；原点不可知时为 0，仅影响声明 Left/Top 的换算。
            basis = new ParentBasis(0, 0, self.ParentWidth, self.ParentHeight);
            return true;
        }

        if (entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentLink)
            && parentLink.ParentEntity.IsValid
            && entityManager.TryGetComponent<ComputedLayoutComponent>(parentLink.ParentEntity, out var parentLayout)
            && parentLayout.Width > 0 && parentLayout.Height > 0)
        {
            basis = new ParentBasis(0, 0, parentLayout.Width, parentLayout.Height);
            return true;
        }

        basis = default;
        return false;
    }

    /// <summary>无布局系统时的兼容兜底：直接写当前 ComputedLayout，保持旧宿主/测试环境可用。</summary>
    private static void WriteComputedFallback(
        EntityManager entityManager, Entity entity, Rectangle boundsPx,
        bool hasParentBasis, in ParentBasis parentBasis)
    {
        var origin = EcsParentOrigin.Resolve(entityManager, entity);
        var computed = entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var current)
            ? current
            : default;
        // EcsParentOrigin 给的是父外框原点；ComputedLayout.Left/Top 与 LayoutSolver 一样包含父内容 inset。
        // 兜底也必须使用同一内容原点，否则无布局系统的宿主会把 Tab/边框偏移再丢掉。
        computed.Left = origin.X + (boundsPx.X + parentBasis.OriginX);
        computed.Top = origin.Y + (boundsPx.Y + parentBasis.OriginY);
        computed.Width = boundsPx.Width;
        computed.Height = boundsPx.Height;
        if (hasParentBasis)
        {
            computed.ParentWidth = parentBasis.Width;
            computed.ParentHeight = parentBasis.Height;
        }

        LayoutComponentWriter.WriteComputed(entityManager, entity, computed);
    }
}
