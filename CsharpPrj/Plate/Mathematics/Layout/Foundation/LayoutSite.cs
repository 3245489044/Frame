using System;

namespace MathematicalAlgorithms.Layout;

/// <summary>中性建筑候选站点：位置、足印、高度、朝向与类型权重，不绑定引擎实体。</summary>
public readonly record struct LayoutSite(
    string SiteId,
    string TypeId,
    double CenterXCm,
    double CenterYCm,
    double CenterZCm,
    double FootprintXCm,
    double FootprintZCm,
    double HeightCm,
    int FloorCount,
    double RotationYaw,
    int SeedKey)
{
    /// <summary>尺寸、高度、朝向必须为有限值；足印与楼层必须合法。</summary>
    public LayoutSite Validate()
    {
        if (string.IsNullOrWhiteSpace(SiteId))
            throw new ArgumentException("站点 ID 不能为空", nameof(SiteId));
        if (string.IsNullOrWhiteSpace(TypeId))
            throw new ArgumentException("站点类型 ID 不能为空", nameof(TypeId));
        if (FootprintXCm <= 0 || FootprintZCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(FootprintXCm), "足印尺寸必须为正");
        if (HeightCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(HeightCm), "建筑高度必须为正");
        if (FloorCount < 1)
            throw new ArgumentOutOfRangeException(nameof(FloorCount), FloorCount, "楼层数必须 >= 1");
        if (!double.IsFinite(CenterXCm) || !double.IsFinite(CenterYCm) || !double.IsFinite(CenterZCm))
            throw new ArgumentOutOfRangeException(nameof(CenterXCm), "站点中心必须是有限值");
        if (!double.IsFinite(RotationYaw))
            throw new ArgumentOutOfRangeException(nameof(RotationYaw), "旋转角必须是有限值");

        return this;
    }
}
