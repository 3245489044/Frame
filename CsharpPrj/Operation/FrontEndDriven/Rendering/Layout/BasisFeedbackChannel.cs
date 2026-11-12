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
    /// <summary>叶控件回流：无 ContainerSize 的控件只回流固有高度（物理外框高度）。</summary>
    public const string LeafTarget = "leaf";

    /// <summary>回流写回后基准来源标记（与 HostBasisSystem 的 host/parentPanel/config 并列，可审计）。</summary>
    public const string PhysicalFeedbackSource = "physical-feedback";

    private readonly EntityManager _entityManager;

    private long _calibrations;

    public BasisFeedbackChannel(EntityManager entityManager)
        => _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));

    /// <summary>成功回流次数（必须可数：脱钩不允许静默）。</summary>
    public long CalibrationCount => _calibrations;

    /// <summary>
    /// 用控件真实尺寸校准实体基准。三种载体：无父的 scope root（HostBasis）、拥有 ContainerSize 的容器（外框）、
    /// 叶控件（无 ContainerSize，只回流固有高度——ComboBox 等固定高控件不服从分配高）。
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

            LayoutComponentWriter.WriteHostBasis(_entityManager, entity, new HostBasisComponent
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
        else if (_entityManager.TryGetComponent<ContainerSizeComponent>(entity, out var size) && size.IsValid)
        {
            // 容器：基准载体 = ContainerSizeComponent 外框（子实体经 ContainerBasisResolver 读其内容框）。
            if (size.Width == physical.Width && size.Height == physical.Height)
                return false;

            LayoutComponentWriter.WriteContainer(_entityManager, entity, size.Left, size.Top, physical.Width, physical.Height);

            calibration = new BasisCalibration(entity, ContainerTarget, ecs, projected, physical);
        }
        else
        {
            // 叶控件：没有 ContainerSize 基准。只对「原生固定高」的单行输入类回流固有高度——
            // ComboBox/DateTimePicker/UpDownBase 的高度被 WinForms 钉在字体行高，声明 0.18H 只画出 22 DIP；
            // 不回流则物理外框贴声明盒顶部绘制，与同排（在盒内垂直居中的）标签中心线错位。
            // 多行文本/日志框/label 等能服从声明高的叶子不进入本通道：对它们做「盒内垂直居中」
            // 只会把文本挤成上下不等留白（顶部对齐语义被破坏），因此按声明类型在此一次性分流。
            if (!IsFixedNativeHeightInput(entity))
                return false;

            if (!_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var leafLayout)
                || leafLayout.Height <= 0)
                return false;

            if (leafLayout.Height == physical.Height)
                return false;

            LayoutComponentWriter.WriteIntrinsicHeight(_entityManager, entity, physical.Height);
            calibration = new BasisCalibration(entity, LeafTarget, ecs, projected, physical);
        }

        // 该实体自身的 ECS 几何同步为「位置取 ECS、尺寸取物理」，使同一判据第二轮不再判为脱钩。
        // 叶控件只回流高度，宽度不动（宽度是分配的产物，冻结物理宽会让错宽永久固化）。
        if (calibration.Target == LeafTarget)
            SyncComputedHeight(entity, physical);
        else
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

    /// <summary>
    /// 原生把高度钉在字体行高、不服从声明高的单行输入类（按声明类型判定，不依赖 Control 实例）。
    /// 只有这些类型允许「固有高 + 声明盒内垂直居中」；其余叶子保持顶部对齐的自有语义。
    /// </summary>
    private bool IsFixedNativeHeightInput(Entity entity)
    {
        if (!_entityManager.TryGetComponent<ControlTypeComponent>(entity, out var type)
            || string.IsNullOrEmpty(type.Type))
        {
            return false;
        }

        return type.Type.ToLowerInvariant() switch
        {
            "combobox" => true,
            "datetimepicker" => true,
            "numericupdown" => true,
            "domainupdown" => true,
            _ => false
        };
    }

    /// <summary>root 的子实体按 ContainerSize 解析可达成区，故回流时必须同步（否则子实体仍读旧尺寸）。</summary>
    private void SyncRootContainerSize(Entity entity, int left, int top, in ProjectionStamp physical)
    {
        if (_entityManager.TryGetComponent<ContainerSizeComponent>(entity, out var current)
            && current.Width == physical.Width && current.Height == physical.Height)
        {
            return;
        }

        LayoutComponentWriter.WriteContainer(_entityManager, entity, left, top, physical.Width, physical.Height);
    }

    /// <summary>只改尺寸：位置（Left/Top）是布局意图的产物，不属于本通道的信任范围。</summary>
    private void SyncComputedSize(Entity entity, in ProjectionStamp physical)
    {
        if (!_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var layout))
            return;

        if (layout.Width == physical.Width && layout.Height == physical.Height)
            return;

        LayoutComponentWriter.WriteComputed(_entityManager, entity, new ComputedLayoutComponent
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

    /// <summary>只改高度：叶控件固有高度回流（宽度属分配产物，冻结物理宽会把错宽永久固化）。</summary>
    private void SyncComputedHeight(Entity entity, in ProjectionStamp physical)
    {
        if (!_entityManager.TryGetComponent<ComputedLayoutComponent>(entity, out var layout))
            return;

        if (layout.Height == physical.Height)
            return;

        LayoutComponentWriter.WriteComputed(_entityManager, entity, new ComputedLayoutComponent
        {
            Left = layout.Left,
            Top = layout.Top,
            Width = layout.Width,
            Height = physical.Height,
            ParentWidth = layout.ParentWidth,
            ParentHeight = layout.ParentHeight,
            Generation = layout.Generation
        });
    }
}
