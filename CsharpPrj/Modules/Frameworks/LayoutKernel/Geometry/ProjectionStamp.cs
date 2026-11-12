#nullable enable

using System;

namespace Modules.Frameworks.LayoutKernel.Geometry;

/// <summary>
/// 投影签名：布局投影幂等判据的不可变快照。
/// <para>三方同形（同一坐标系 = 父相对）：ECS 目标 / 已投影标记 / 物理结果。</para>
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

    /// <summary>结算代次（来源证据，不参与"是否需要重投影"判定：代次每趟递增而几何可不变）。</summary>
    public long Generation { get; }

    /// <summary>矩形完全一致（位置 + 尺寸）。</summary>
    public bool SameBounds(in ProjectionStamp other)
        => Left == other.Left && Top == other.Top && Width == other.Width && Height == other.Height;

    /// <summary>尺寸一致（位置可合法地不同：位置由布局决定，尺寸才是基准脱钩的判据）。</summary>
    public bool SameSize(in ProjectionStamp other)
        => Width == other.Width && Height == other.Height;

    public bool Equals(ProjectionStamp other) => SameBounds(other) && Generation == other.Generation;

    public override bool Equals(object? obj) => obj is ProjectionStamp other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Left, Top, Width, Height, Generation);

    public override string ToString() => $"{Left},{Top},{Width},{Height}@g{Generation}";
}

/// <summary>投影判据结论（三种必须显式区分的情况 + 位置漂移这一独立分支）。</summary>
public enum ProjectionDecision
{
    /// <summary>三方一致 → 跳过（零写入）。</summary>
    Consistent,

    /// <summary>布局目标相对上一次投影已变化 → 正常重投影。</summary>
    EcsAdvanced,

    /// <summary>布局与标记一致，但物理位置漂移（尺寸一致）→ 重投影位置，不做基准回流。</summary>
    PhysicalDrift,

    /// <summary>布局与标记一致（幂等判据会回答"已投影"），但物理尺寸脱钩 → 必须先回流校准基准确认。</summary>
    BasisDecoupled
}

/// <summary>投影判据结论 + 派生动作。</summary>
public readonly struct ProjectionVerdict
{
    public ProjectionVerdict(ProjectionDecision decision) => Decision = decision;

    public ProjectionDecision Decision { get; }

    /// <summary>是否需要物理写入（Consistent 之外全部需要）。</summary>
    public bool RequiresProjection => Decision != ProjectionDecision.Consistent;

    /// <summary>是否必须先回流校准基准再投影。</summary>
    public bool RequiresBasisCalibration => Decision == ProjectionDecision.BasisDecoupled;
}

/// <summary>
/// 投影幂等判据（唯一实现）：布局版本（目标 + 标记）与物理 Bounds 同时参与判定。
/// <para>顺序即语义：① 布局变了 → 重投影；② 布局没变但物理尺寸脱钩 → 基准回流；③ 仅位置漂移 → 重投影位置。</para>
/// <para>纯函数、无 I/O，投影入口与单测共用本实现。</para>
/// </summary>
public static class ProjectionGuard
{
    public static ProjectionVerdict Evaluate(
        bool hasProjectedMarker,
        in ProjectionStamp target,
        in ProjectionStamp projected,
        in ProjectionStamp physical)
    {
        if (!hasProjectedMarker || !projected.SameBounds(target))
            return new ProjectionVerdict(ProjectionDecision.EcsAdvanced);

        if (!physical.SameSize(target))
            return new ProjectionVerdict(ProjectionDecision.BasisDecoupled);

        if (!physical.SameBounds(target))
            return new ProjectionVerdict(ProjectionDecision.PhysicalDrift);

        return new ProjectionVerdict(ProjectionDecision.Consistent);
    }
}
