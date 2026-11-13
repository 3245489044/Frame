#nullable enable

using System;
using System.Windows.Forms;
using FrontEndDriven.ECS.Components;
using TConfig.ECS.Components;
using KernelProjectionGuard = Modules.Frameworks.LayoutKernel.Geometry.ProjectionGuard;
using KernelStamp = Modules.Frameworks.LayoutKernel.Geometry.ProjectionStamp;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 投影签名：布局投影幂等判据的不可变快照。
/// <para>三方同形（同一坐标系 = 父相对）：</para>
/// <list type="bullet">
///   <item>ECS 目标：<see cref="ComputedLayoutComponent"/> 换算出的父相对 bounds（含结算代次）；</item>
///   <item>已投影标记：<see cref="ProjectedLayoutComponent"/>（上一次真正写到物理的 ECS 目标）；</item>
///   <item>物理结果：控件当前 <see cref="Control.Bounds"/>（唯一的物理读回口径）。</item>
/// </list>
/// <para>判据只允许经 <see cref="ProjectionGuard"/> 实现一次，投影入口不得各写一份比较。</para>
/// </summary>
public readonly struct ProjectionStamp : IEquatable<ProjectionStamp>
{
    public ProjectionStamp(int left, int top, int width, int height, long generation = 0)
    {
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        Generation = generation;
    }

    public int Left { get; }

    public int Top { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>ECS 结算代次（来源证据，不参与「是否需要重投影」判定：代次每趟递增而几何可不变）。</summary>
    public long Generation { get; }

    /// <summary>ECS 目标（父相对：ComputedLayout − ECS 父原点）。</summary>
    public static ProjectionStamp From(in ComputedLayoutComponent layout, int relLeft, int relTop)
        => new(relLeft, relTop, layout.Width, layout.Height, layout.Generation);

    /// <summary>已投影标记。</summary>
    public static ProjectionStamp From(in ProjectedLayoutComponent projected)
        => new(projected.Left, projected.Top, projected.Width, projected.Height, projected.Generation);

    /// <summary>物理读回（控件当前父相对 Bounds）。</summary>
    public static ProjectionStamp From(Control control)
        => new(control.Left, control.Top, control.Width, control.Height);

    /// <summary>矩形完全一致（位置 + 尺寸）。</summary>
    public bool SameBounds(in ProjectionStamp other)
        => ToKernel().SameBounds(other.ToKernel());

    /// <summary>尺寸一致（位置可合法地不同：位置由 ECS 决定，尺寸才是基准脱钩的判据）。</summary>
    public bool SameSize(in ProjectionStamp other)
        => ToKernel().SameSize(other.ToKernel());

    public bool Equals(ProjectionStamp other) => SameBounds(other) && Generation == other.Generation;

    public override bool Equals(object? obj) => obj is ProjectionStamp other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Left, Top, Width, Height, Generation);

    public override string ToString() => $"{Left},{Top},{Width},{Height}@g{Generation}";

    internal readonly KernelStamp ToKernel() => new(Left, Top, Width, Height, Generation);
}

/// <summary>
/// 投影判据结论（三种必须显式区分的情况 + 位置漂移这一独立分支）。
/// <para>唯一转换点：值集以内核 <see cref="Modules.Frameworks.LayoutKernel.Geometry.ProjectionDecision"/>
/// 的成员显式绑定（数值锁定）；本枚举只为保持既有公开签名而保留，禁止另立值或改序。</para>
/// </summary>
public enum ProjectionDecision
{
    /// <summary>ECS 目标、已投影标记、物理结果三者一致 → 跳过（零 SetBounds）。</summary>
    Consistent = (int)Modules.Frameworks.LayoutKernel.Geometry.ProjectionDecision.Consistent,

    /// <summary>ECS 目标相对上一次投影已变化 → 正常重投影。</summary>
    EcsAdvanced = (int)Modules.Frameworks.LayoutKernel.Geometry.ProjectionDecision.EcsAdvanced,

    /// <summary>ECS 与标记一致，但物理位置漂移（尺寸一致）→ 重投影位置，不做基准回流。</summary>
    PhysicalDrift = (int)Modules.Frameworks.LayoutKernel.Geometry.ProjectionDecision.PhysicalDrift,

    /// <summary>
    /// ECS 与标记一致（幂等判据会回答「已投影」），但物理<b>尺寸</b>与 ECS 基准脱钩 →
    /// 必须先经基准回流通道用物理尺寸校准 ECS 基准，再投影；该情况必须计数/记录，不得静默。
    /// </summary>
    BasisDecoupled = (int)Modules.Frameworks.LayoutKernel.Geometry.ProjectionDecision.BasisDecoupled
}

/// <summary>投影判据结论 + 派生动作（是否需要写入、是否需要基准回流）。</summary>
public readonly struct ProjectionVerdict
{
    public ProjectionVerdict(ProjectionDecision decision) => Decision = decision;

    public ProjectionDecision Decision { get; }

    /// <summary>是否需要物理写入（Consistent 之外全部需要）。</summary>
    public bool RequiresProjection => Decision != ProjectionDecision.Consistent;

    /// <summary>是否必须先回流校准 ECS 基准再投影。</summary>
    public bool RequiresBasisCalibration => Decision == ProjectionDecision.BasisDecoupled;
}

/// <summary>
/// 投影幂等判据（唯一实现）：ECS 版本（目标 + 标记）与物理 Bounds 快照同时参与判定。
/// <para>顺序即语义：① ECS 变了 → 正常重投影；② ECS 没变但物理尺寸脱钩 → 基准回流；③ 仅位置漂移 → 重投影。</para>
/// <para>纯函数、无 I/O，投影入口（比例目标 / 分割容器）与单测共用本实现。</para>
/// </summary>
public static class ProjectionGuard
{
    public static ProjectionVerdict Evaluate(
        bool hasProjectedMarker,
        in ProjectionStamp ecs,
        in ProjectionStamp projected,
        in ProjectionStamp physical)
    {
        // 判定顺序与分支必须只在内核里有一份：本方法只做平台类型 ↔ 值对象映射。
        // 结论映射按数值直转（值集已在枚举声明处绑定内核成员），不设默认分支吞未识别值。
        var verdict = KernelProjectionGuard.Evaluate(
            hasProjectedMarker, ecs.ToKernel(), projected.ToKernel(), physical.ToKernel());

        return new ProjectionVerdict((ProjectionDecision)(int)verdict.Decision);
    }
}
