using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Stochastic;

namespace MathematicalAlgorithms.Layout.Sampling;

/// <summary>
/// 确定性站点采样：按根种子派生区域/站点子流，生成候选类型、位置抖动和朝向。
/// <para>采样不读取世界实体，不裁决占用；输出站点交由布局规划器足印化。</para>
/// </summary>
public sealed class SiteSampler
{
    private readonly LayoutGridSpec _grid;
    private readonly LayoutConstraints _constraints;
    private readonly RandomScope _scope;

    public SiteSampler(LayoutGridSpec grid, LayoutConstraints constraints, RandomScope scope)
    {
        _grid = grid.Validate();
        _constraints = constraints.Validate();
        _scope = scope;
    }

    /// <summary>按类型权重与站点预算生成候选站点。</summary>
    public IReadOnlyList<LayoutSite> Sample(
        IReadOnlyList<SiteTypeDescriptor> types,
        IReadOnlyList<(double XCm, double ZCm)> anchors)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(anchors);
        if (types.Count == 0) throw new ArgumentException("站点类型不能为空", nameof(types));

        var weights = new double[types.Count];
        for (int i = 0; i < types.Count; i++)
            weights[i] = types[i].Weight;

        var fallback = types[0].Validate();
        var sites = new List<LayoutSite>(_constraints.MaxSites);

        for (int siteIndex = 0; siteIndex < _constraints.MaxSites; siteIndex++)
        {
            var siteScope = _scope.Child("site").Child(siteIndex);
            var stream = siteScope.Stream();

            var anchor = anchors[siteIndex % anchors.Count];
            var type = fallback;
            if (types.Count > 0)
            {
                int typeIndex = stream.NextWeightedIndex(weights);
                type = types[typeIndex];
            }

            double jitterX = type.JitterXCm > 0 ? stream.NextRange(-type.JitterXCm, type.JitterXCm) : 0.0;
            double jitterZ = type.JitterZCm > 0 ? stream.NextRange(-type.JitterZCm, type.JitterZCm) : 0.0;
            double yaw = type.MaxRotationYaw > 0 ? stream.NextRange(-type.MaxRotationYaw, type.MaxRotationYaw) : 0.0;

            var site = new LayoutSite(
                SiteId: $"site-{siteIndex}",
                TypeId: type.TypeId,
                CenterXCm: anchor.XCm + jitterX,
                CenterYCm: _grid.CenterY(_grid.MinY),
                CenterZCm: anchor.ZCm + jitterZ,
                FootprintXCm: type.FootprintXCm,
                FootprintZCm: type.FootprintZCm,
                HeightCm: type.HeightCm,
                FloorCount: type.FloorCount,
                RotationYaw: yaw,
                SeedKey: (int)siteScope.Key);

            sites.Add(site);
        }

        return sites;
    }
}

/// <summary>站点类型中性描述：权重、足印、高度、楼层与抖动范围。</summary>
public readonly record struct SiteTypeDescriptor(
    string TypeId,
    double Weight,
    double FootprintXCm,
    double FootprintZCm,
    double HeightCm,
    int FloorCount,
    double JitterXCm,
    double JitterZCm,
    double MaxRotationYaw)
{
    /// <summary>类型参数合法性校验。</summary>
    public SiteTypeDescriptor Validate()
    {
        if (string.IsNullOrWhiteSpace(TypeId))
            throw new ArgumentException("类型 ID 不能为空", nameof(TypeId));
        if (!(Weight >= 0) || double.IsNaN(Weight))
            throw new ArgumentOutOfRangeException(nameof(Weight), Weight, "权重必须为有限非负数");
        if (FootprintXCm <= 0 || FootprintZCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(FootprintXCm), "足印尺寸必须为正");
        if (HeightCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(HeightCm), "高度必须为正");
        if (FloorCount < 1)
            throw new ArgumentOutOfRangeException(nameof(FloorCount), FloorCount, "楼层数必须 >= 1");
        if (JitterXCm < 0 || JitterZCm < 0)
            throw new ArgumentOutOfRangeException(nameof(JitterXCm), "抖动范围不能为负");
        if (MaxRotationYaw < 0 || double.IsNaN(MaxRotationYaw))
            throw new ArgumentOutOfRangeException(nameof(MaxRotationYaw), "最大旋转角必须为有限非负数");

        return this;
    }
}
