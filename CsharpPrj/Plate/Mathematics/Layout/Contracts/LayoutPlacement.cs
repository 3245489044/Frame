using System;
using System.Collections.Generic;

namespace MathematicalAlgorithms.Layout;

/// <summary>布局拒绝原因（中性枚举；不绑定玩法/材质）。</summary>
public enum PlacementRejectionReason
{
    /// <summary>未拒绝。</summary>
    None = 0,

    /// <summary>站点或足印超出世界边界。</summary>
    OutOfBounds = 1,

    /// <summary>足印与现有实体冲突。</summary>
    SolidConflict = 2,

    /// <summary>与已接受站点足印重叠。</summary>
    LayoutOverlap = 3,

    /// <summary>间距/邻接约束被违反。</summary>
    SpacingViolation = 4,

    /// <summary>足印底面无支撑列。</summary>
    NoSupport = 5,

    /// <summary>起点已在实体内或以该点接触会穿模。</summary>
    StartBlocked = 6,

    /// <summary>落地收敛失败或重采样不一致。</summary>
    NonConvergent = 7,

    /// <summary>类型权重或规则拒绝。</summary>
    TypeRejected = 8,
}

/// <summary>单站点布局结果：接受/拒绝、足印、落点与诊断标签。不可变。</summary>
public sealed record LayoutPlacement
{
    public LayoutPlacement(
        LayoutSite site,
        LayoutFootprint? footprint,
        double centerXCm,
        double centerYCm,
        double centerZCm,
        double supportYCm,
        bool accepted,
        PlacementRejectionReason reason,
        IReadOnlyList<string> rejectionTags)
    {
        Site = site.Validate();
        Footprint = footprint;
        CenterXCm = centerXCm;
        CenterYCm = centerYCm;
        CenterZCm = centerZCm;
        SupportYCm = supportYCm;
        Accepted = accepted;
        Reason = reason;
        RejectionTags = rejectionTags ?? Array.Empty<string>();

        if (accepted && footprint is null)
            throw new ArgumentException("已接受站点必须携带足印", nameof(footprint));
        if (!double.IsFinite(centerXCm) || !double.IsFinite(centerYCm) || !double.IsFinite(centerZCm))
            throw new ArgumentOutOfRangeException(nameof(centerXCm), "落点中心必须是有限值");
    }

    /// <summary>原始候选站点。</summary>
    public LayoutSite Site { get; }

    /// <summary>裁决后的足印；拒绝时可为 null。</summary>
    public LayoutFootprint? Footprint { get; }

    public double CenterXCm { get; }
    public double CenterYCm { get; }
    public double CenterZCm { get; }

    /// <summary>支撑顶面高度（cm）；无支撑时为 0。</summary>
    public double SupportYCm { get; }

    /// <summary>是否接受落位。</summary>
    public bool Accepted { get; }

    /// <summary>拒绝原因；接受时为 <see cref="PlacementRejectionReason.None"/>。</summary>
    public PlacementRejectionReason Reason { get; }

    /// <summary>诊断标签（只读），例如冲突格、间距方向、支撑列状态。</summary>
    public IReadOnlyList<string> RejectionTags { get; }

    /// <summary>构造拒绝结果（足印置空，落点沿用站点中心）。</summary>
    public static LayoutPlacement Rejected(
        LayoutSite site,
        PlacementRejectionReason reason,
        IReadOnlyList<string> tags) =>
        new(site, null, site.CenterXCm, site.CenterYCm, site.CenterZCm, 0, false, reason, tags);
}
