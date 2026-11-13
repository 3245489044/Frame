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

        if (LayoutQuery.IsFixedPixels(entityManager, entity))
        {
            var pixel = entityManager.GetComponent<PixelLayoutComponent>(entity);
            if (pixel.Unit == 1)
            {
                pixel.Left = boundsPx.X;
                pixel.Top = boundsPx.Y;
                pixel.Width = boundsPx.Width;
                pixel.Height = boundsPx.Height;
            }
            else
            {
                pixel.Left = SurfaceLocMath.PixelsToDipsRound(boundsPx.X, dpi);
                pixel.Top = SurfaceLocMath.PixelsToDipsRound(boundsPx.Y, dpi);
                pixel.Width = SurfaceLocMath.PixelsToDipsRound(boundsPx.Width, dpi);
                pixel.Height = SurfaceLocMath.PixelsToDipsRound(boundsPx.Height, dpi);
            }

            entityManager.AddOrSetComponent(entity, pixel);
            detail = "fixed-pixels";
        }
        else if (entityManager.TryGetComponent<ProportionalLayoutComponent>(entity, out var proportional))
        {
            if (!TryResolveParentSize(entityManager, card, entity, out var parentWidth, out var parentHeight))
            {
                detail = "no-parent-basis";
                return false;
            }

            proportional.Left = boundsPx.X / (float)parentWidth;
            proportional.Top = boundsPx.Y / (float)parentHeight;
            proportional.Width = boundsPx.Width / (float)parentWidth;
            proportional.Height = boundsPx.Height / (float)parentHeight;
            entityManager.AddOrSetComponent(entity, proportional);
            detail = "proportional";
        }
        else
        {
            detail = "no-layout-source";
            return false;
        }

        // 同步写 ComputedLayout：让"已投影"的当前值与本趟重算结果一致，避免落位后第一次重排再跳一次。
        var origin = EcsParentOrigin.Resolve(entityManager, entity);
        var computed = entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var current)
            ? current
            : default;
        computed.Left = origin.X + boundsPx.X;
        computed.Top = origin.Y + boundsPx.Y;
        computed.Width = boundsPx.Width;
        computed.Height = boundsPx.Height;
        if ((computed.ParentWidth <= 0 || computed.ParentHeight <= 0)
            && TryResolveParentSize(entityManager, card, entity, out var width, out var height))
        {
            computed.ParentWidth = width;
            computed.ParentHeight = height;
        }

        LayoutComponentWriter.WriteComputed(entityManager, entity, computed);

        // 一次重投影：优先走反应式布局子系统（与 resize 完全同一条链路）。
        var scope = entityManager.TryGetComponent<ScopeComponent>(entity, out var scopeComponent)
            ? scopeComponent.Scope
            : null;
        if (string.IsNullOrWhiteSpace(scope))
        {
            detail += ":no-reproject";
            return true;
        }

        var subsystem = AppServiceProvider.Resolve<LayoutSubsystem>();
        if (subsystem is not null)
        {
            subsystem.ReflowNow(scope!);
            return true;
        }

        // 兜底：直接跑"重算 + 投影"两步（测试环境与未注册子系统的宿主）。
        var layoutSystem = AppServiceProvider.Resolve<LayoutSystem>();
        var projector = AppServiceProvider.Resolve<LayoutProjector>();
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

    /// <summary>控件 → 实体：先按名（权威 name→entity 索引），再按实体→控件反向扫描（同名覆盖场景兜底）。</summary>
    private static Entity ResolveEntity(ControlPool pool, Control card)
    {
        if (!string.IsNullOrWhiteSpace(card.Name))
        {
            var byName = pool.GetEntity(card.Name);
            if (byName.IsValid) return byName;
        }

        foreach (var entity in pool.GetAllEntities())
        {
            if (ReferenceEquals(pool.GetControl(entity), card)) return entity;
        }

        // 注意：Entity 是 struct 且 IsValid = Id>=0 && Version>=0，default(Entity)=(0,0) 会被判为"有效"，
        // 绝不能返回 default —— 否则"未注册"会静默走到 no-layout-source，失败分支永远不可达。
        return Entity.Invalid;
    }

    /// <summary>父容器尺寸（像素）：优先组件里记录的 <c>ParentWidth/ParentHeight</c>，再父实体 ComputedLayout，最后父控件 ClientSize。</summary>
    private static bool TryResolveParentSize(
        EntityManager entityManager, Control card, Entity entity, out int width, out int height)
    {
        width = 0;
        height = 0;

        if (entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var self)
            && self.ParentWidth > 0 && self.ParentHeight > 0)
        {
            width = self.ParentWidth;
            height = self.ParentHeight;
            return true;
        }

        if (entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parent)
            && parent.ParentEntity.IsValid
            && entityManager.TryGetComponent<ComputedLayoutComponent>(parent.ParentEntity, out var parentLayout)
            && parentLayout.Width > 0 && parentLayout.Height > 0)
        {
            width = parentLayout.Width;
            height = parentLayout.Height;
            return true;
        }

        if (card.Parent is { } control && control.ClientSize.Width > 0 && control.ClientSize.Height > 0)
        {
            width = control.ClientSize.Width;
            height = control.ClientSize.Height;
            return true;
        }

        return false;
    }
}
