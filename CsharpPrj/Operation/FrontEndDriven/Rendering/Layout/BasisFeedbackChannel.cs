#nullable enable

using System;
using ECS.Core;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Components;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 一次基准回流的取证记录：实体、基准载体（host/container）、脱钩前的 ECS 目标 / 已投影标记 / 物理结果。
/// </summary>
public readonly struct BasisCalibration
{
    public BasisCalibration(
        Entity entity, string target,
        in ProjectionStamp ecs, in ProjectionStamp projected, in ProjectionStamp physical)
    {
        Entity = entity;
        Target = target;
        Ecs = ecs;
        Projected = projected;
        Physical = physical;
    }

    public Entity Entity { get; }

    /// <summary>回流写回位置：<c>host</c>（HostBasisComponent）或 <c>container</c>（ContainerSizeComponent）。</summary>
    public string Target { get; }

    public ProjectionStamp Ecs { get; }

    public ProjectionStamp Projected { get; }

    public ProjectionStamp Physical { get; }

    public override string ToString()
        => $"entity={Entity},target={Target},ecs={Ecs},projected={Projected},physical={Physical}";
}

/// <summary>
/// 物理基准回流通道：ECS 基准与其物理结果之间唯一的反向写入口。
/// <para>背景：布局基准的每一跳都在 ECS 内部自引用（父子尺寸互抄），物理尺寸只在校准根节点时进入一次；
/// 一旦某一跳与物理脱钩，ECS 会一直「自洽」，<see cref="ProjectionGuard"/> 的旧式判据因此永久回答「已投影」。</para>
/// <para>契约：只在判据判定为 <see cref="ProjectionDecision.BasisDecoupled"/> 时调用；只回流<b>尺寸</b>——
/// 位置仍由 ECS 决定（位置漂移走正常重投影，绝不把错误摆位固化成基准）。</para>
/// <para>写回后该实体的子实体通过与解析基准比较即判脏（无需逐子孙标记），下一次重算由布局子系统调度。</para>
/// </summary>
public sealed class BasisFeedbackChannel
{
    public const string HostTarget = "host";
    public const string ContainerTarget = "container";

    /// <summary>回流写回后基准来源标记（与 HostBasisSystem 的 host/parentPanel/config 并列，可审计）。</summary>
    public const string PhysicalFeedbackSource = "physical-feedback";

    private readonly EntityManager _entityManager;

    private long _calibrations;

    public BasisFeedbackChannel(EntityManager entityManager)
        => _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));

    /// <summary>成功回流次数（必须可数：脱钩不允许静默）。</summary>
    public long CalibrationCount => _calibrations;

    /// <summary>
    /// 用控件真实尺寸校准实体基准。仅对「基准承载者」生效（无父的 scope root / 拥有 ContainerSize 的容器）；
    /// 叶控件尺寸不符属于正常重投影范围，返回 false 由调用方照常投影。
    /// </summary>
    public bool TryCalibrate(
        Entity entity, in ProjectionStamp ecs, in ProjectionStamp projected, in ProjectionStamp physical,
        out BasisCalibration calibration)
    {
        calibration = default;

        // 物理尺寸是回流的内容，0/负值不是可校准事实（原生尚未布局/控件未就绪）。
        if (physical.Width <= 0 || physical.Height <= 0)
            return false;

        bool hasParent = _entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentComp)
                         && parentComp.ParentEntity.IsValid;

        if (!hasParent)
        {
            // scope root：基准载体 = HostBasisComponent（尺寸），子实体的可达成区还经 root 的 ContainerSize。
            if (!_entityManager.TryGetComponent<HostBasisComponent>(entity, out var basis) || !basis.IsValid)
                return false;

            if (basis.Width == physical.Width && basis.Height == physical.Height)
                return false;

            _entityManager.AddOrSetComponent(entity, new HostBasisComponent
            {
                Left = basis.Left,
                Top = basis.Top,
                Width = physical.Width,
                Height = physical.Height,
                BasisSource = PhysicalFeedbackSource
            });

            SyncRootContainerSize(entity, basis.Left, basis.Top, physical);
            calibration = new BasisCalibration(entity, HostTarget, ecs, projected, physical);
        }
        else
        {
            // 容器：基准载体 = ContainerSizeComponent（子实体经 ContainerBasisResolver 解析它）。
            if (!_entityManager.TryGetComponent<ContainerSizeComponent>(entity, out var size) || !size.IsValid)
                return false;

            if (size.Width == physical.Width && size.Height == physical.Height)
                return false;

            _entityManager.AddOrSetComponent(entity, new ContainerSizeComponent
            {
                Left = size.Left,
                Top = size.Top,
                Width = physical.Width,
                Height = physical.Height
            });

            calibration = new BasisCalibration(entity, ContainerTarget, ecs, projected, physical);
        }

        // 该实体自身的 ECS 几何同步为「位置取 ECS、尺寸取物理」，使同一判据第二轮不再判为脱钩。
        SyncComputedSize(entity, physical);

        _calibrations++;
        FrontEndDrivenLog.Log("LayoutProjection_basis_reflow", new
        {
            entity = entity.ToString(),
            target = calibration.Target,
            ecs = calibration.Ecs.ToString(),
            projected = calibration.Projected.ToString(),
            physical = calibration.Physical.ToString(),
            calibrations = _calibrations
        });

        return true;
    }

    /// <summary>root 的子实体按 ContainerSize 解析可达成区，故回流时必须同步（否则子实体仍读旧尺寸）。</summary>
    private void SyncRootContainerSize(Entity entity, int left, int top, in ProjectionStamp physical)
    {
        if (_entityManager.TryGetComponent<ContainerSizeComponent>(entity, out var current)
            && current.Width == physical.Width && current.Height == physical.Height)
        {
            return;
        }

        _entityManager.AddOrSetComponent(entity, new ContainerSizeComponent
        {
            Left = left,
            Top = top,
            Width = physical.Width,
            Height = physical.Height
        });
    }

    /// <summary>只改尺寸：位置（Left/Top）是布局意图的产物，不属于本通道的信任范围。</summary>
    private void SyncComputedSize(Entity entity, in ProjectionStamp physical)
    {
        if (!_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var layout))
            return;

        if (layout.Width == physical.Width && layout.Height == physical.Height)
            return;

        _entityManager.AddOrSetComponent(entity, new ComputedLayoutComponent
        {
            Left = layout.Left,
            Top = layout.Top,
            Width = physical.Width,
            Height = physical.Height,
            ParentWidth = layout.ParentWidth,
            ParentHeight = layout.ParentHeight,
            Generation = layout.Generation
        });
    }
}
