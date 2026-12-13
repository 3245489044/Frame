using System;

namespace MathematicalAlgorithms.Layout;

/// <summary>布局约束：间距、足印余量、支撑扫描深度与站点预算，全部由调用方注入。</summary>
public readonly record struct LayoutConstraints(
    double MinSpacingXCm,
    double MinSpacingZCm,
    double FootprintMarginCm,
    double SupportDepthCm,
    int MaxSites,
    int MaxCandidatesPerSite)
{
    /// <summary>约束参数必须非负；站点预算必须为正；支撑深度必须为正。</summary>
    public LayoutConstraints Validate()
    {
        if (double.IsNaN(MinSpacingXCm) || double.IsNaN(MinSpacingZCm) || MinSpacingXCm < 0 || MinSpacingZCm < 0)
            throw new ArgumentOutOfRangeException(nameof(MinSpacingXCm), "间距必须为有限非负数");
        if (double.IsNaN(FootprintMarginCm) || FootprintMarginCm < 0)
            throw new ArgumentOutOfRangeException(nameof(FootprintMarginCm), "足印余量不能为负");
        if (!(SupportDepthCm > 0) || double.IsNaN(SupportDepthCm))
            throw new ArgumentOutOfRangeException(nameof(SupportDepthCm), SupportDepthCm, "支撑扫描深度必须为正");
        if (MaxSites <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxSites), MaxSites, "站点预算必须为正");
        if (MaxCandidatesPerSite <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxCandidatesPerSite), MaxCandidatesPerSite, "单站点候选次数必须为正");

        return this;
    }
}
