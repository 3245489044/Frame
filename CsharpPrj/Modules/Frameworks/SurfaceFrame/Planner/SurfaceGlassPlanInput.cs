#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceFrame;

/// <summary>
/// 本面背板事实（计划输入）：是否**真的**可采样 + 采样键。
/// <para>与载体能力分离：能力回答「载体能兑现哪些算子」，本事实回答「这一面此刻有没有可读来源」。
/// 模糊是否降级只看本事实；执行器不再需要「计划说有、运行时丢弃」的二次判断。</para>
/// </summary>
/// <param name="Sampled">本面是否可采样背板。</param>
/// <param name="Key">采样键（空串 = 不采样）。</param>
public readonly record struct SurfaceBackdropPlanFact(bool Sampled, string Key)
{
    /// <summary>无背板事实（不可采样、无键）。</summary>
    public static readonly SurfaceBackdropPlanFact None = new(false, string.Empty);

    /// <summary>可采样（键必须非空）。</summary>
    /// <param name="key">采样键。</param>
    public static SurfaceBackdropPlanFact SampledWith(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            throw new ArgumentException("可采样背板必须给出键（空键等于不可采样）。", nameof(key));
        }

        return new SurfaceBackdropPlanFact(true, key);
    }
}

/// <summary>
/// 玻璃事实（计划输入）：是否玻璃面 + 背板事实 + 已按载体能力归一的光学项。
/// <para>光学项为空 ⇒ 该面不产生玻璃专属步骤（模糊必须经能力协商，不能由执行器临时判断）。</para>
/// </summary>
/// <param name="IsGlass">本面是否玻璃面（宿主/槽裁决结论）。</param>
/// <param name="Backdrop">背板事实（是否可采样 + 键）。</param>
/// <param name="OpticalOps">可用光学算子（已按载体能力归一）。</param>
public sealed record SurfaceGlassPlanInput(
    bool IsGlass,
    SurfaceBackdropPlanFact Backdrop,
    IReadOnlyList<SurfaceDrawOp> OpticalOps)
{
    /// <summary>非玻璃面（无背板、无光学项）。</summary>
    public static readonly SurfaceGlassPlanInput Opaque =
        new(false, SurfaceBackdropPlanFact.None, Array.Empty<SurfaceDrawOp>());

    /// <summary>背板键（空串 = 不采样背板）。</summary>
    public string BackdropKey => Backdrop.Key;

    /// <summary>背板是否可采样（玻璃面且本面背板事实为可采样）。</summary>
    public bool BackdropAvailable => IsGlass && Backdrop.Sampled;
}
