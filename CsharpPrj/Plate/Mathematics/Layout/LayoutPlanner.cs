using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Layout.Sampling;
using MathematicalAlgorithms.Layout.Footprinting;
using MathematicalAlgorithms.Stochastic;

namespace MathematicalAlgorithms.Layout;

/// <summary>
/// 布局规划总入口：类型/锚点采样 → 裁决管线 → 不可变结果。
/// <para>纯算法层：不引用引擎实体，不直接读写矩阵编辑存储；判定口径可由策略替换。</para>
/// </summary>
public sealed class LayoutPlanner
{
    private readonly LayoutGridSpec _grid;
    private readonly LayoutConstraints _constraints;
    private readonly ILayoutPlacementPolicy _policy;

    public LayoutPlanner(LayoutGridSpec grid, LayoutConstraints constraints, ILayoutPlacementPolicy? policy = null)
    {
        _grid = grid.Validate();
        _constraints = constraints.Validate();
        _policy = policy ?? new AxisAlignedFootprintPolicy();
    }

    /// <summary>按类型、锚点和种子完成布局裁决。</summary>
    public LayoutPlanResult Plan(
        IReadOnlyList<SiteTypeDescriptor> types,
        IReadOnlyList<(double XCm, double ZCm)> anchors,
        int seed,
        ILayoutOccupancyProbe probe)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(probe);

        var validTypes = new List<SiteTypeDescriptor>(types.Count);
        foreach (var type in types)
            validTypes.Add(type.Validate());

        var scope = RandomScope.Root(seed).Child("layout");
        var sampler = new SiteSampler(_grid, _constraints, scope);
        var candidates = sampler.Sample(validTypes, anchors);

        var pipeline = new LayoutPlacementPipeline(_grid, _constraints, _policy);
        return pipeline.Resolve(candidates, probe);
    }
}
