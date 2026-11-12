#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Policies;

/// <summary>信息密度档（LY4）：只选择节奏表里的一组值，不参与几何算法。</summary>
public enum DensityClass
{
    /// <summary>紧凑：gap 8 / inset 4 DIP。</summary>
    Compact,

    /// <summary>常规：gap 16 / inset 8 DIP（与存量页面实测节奏一致）。</summary>
    Regular,

    /// <summary>宽松：gap 24 / inset 12 DIP。</summary>
    Comfortable,
}

/// <summary>密度档解析结果（物理 px）：排布原语只消费这三个数，不再各自查表。</summary>
public readonly struct DensityMetrics
{
    public DensityMetrics(int gapPx, int insetPx, int minSizePx)
    {
        GapPx = gapPx;
        InsetPx = insetPx;
        MinSizePx = minSizePx;
    }

    /// <summary>相邻项间距（物理 px）。</summary>
    public int GapPx { get; }

    /// <summary>内容内衬（物理 px，四边同值）。</summary>
    public int InsetPx { get; }

    /// <summary>控件最小边长（物理 px）。</summary>
    public int MinSizePx { get; }
}

/// <summary>
/// 节奏层（LY4）唯一实现：<c>SpacingScale = 4/8/12/16/24/32</c>（DIP）与
/// <c>DensityClass ∈ {compact, regular, comfortable}</c> → gap/inset/minSize（物理 px）。
/// <para>纯查表，无 I/O、无状态：声明面只引用步长序号或密度档，数值口径只在本文出现一次。</para>
/// <para>步长序号是 token 引用（<c>space.0…space.5</c>），越界即声明错误，直接抛出不静默夹取。</para>
/// </summary>
public static class SpacingScalePolicy
{
    /// <summary>六档节奏步长（DIP）：4/8/12/16/24/32。</summary>
    private static readonly int[] StepDipTable = { 4, 8, 12, 16, 24, 32 };

    /// <summary>步长档数（token 序号上界 = 档数 − 1）。</summary>
    public static int StepCount => StepDipTable.Length;

    /// <summary>步长序号 → DIP（越界抛 <see cref="ArgumentOutOfRangeException"/>）。</summary>
    public static int StepDip(int stepIndex)
    {
        if (stepIndex < 0 || stepIndex >= StepDipTable.Length)
            throw new ArgumentOutOfRangeException(nameof(stepIndex), stepIndex, "节奏步长序号必须在 [0, StepCount) 内");

        return StepDipTable[stepIndex];
    }

    /// <summary>步长序号 → 物理 px（唯一换算口径 <see cref="DipScale"/>）。</summary>
    public static int StepPx(int stepIndex, int dpi) => DipScale.ToPixels(StepDip(stepIndex), dpi);

    /// <summary>
    /// 密度档 → (gap, inset, minSize) 物理 px。
    /// <para>取值依据（可复算，见实施记录 §8）：</para>
    /// <list type="bullet">
    /// <item>regular.gap = 13 份真实配置「组内 gap 众数」的中位数（n=24，中位数与众数均为 16 px @96 dpi），
    /// 取节奏表成员 16 DIP。</item>
    /// <item>compact / comfortable.gap = regular 在节奏表上的相邻档（16 → 8 / 24），三档互不相同且都是表成员。</item>
    /// <item>inset 取自 <c>Config\ui\ui.ushar</c> 的 <c>pad_md</c> 分量：compact <c>"4 8"</c> → 4；
    /// light（即 comfortable）<c>"8 12"</c> → 8 / 12。</item>
    /// <item>minSize = 叶控件高 p10（34 px）向下取节奏表成员 32 DIP；**三档同值**——
    /// V3 要求控件外框尺寸不随密度档改变，只有 gap/inset 变。</item>
    /// </list>
    /// </summary>
    public static DensityMetrics Resolve(DensityClass densityClass, int dpi)
    {
        var (gapDip, insetDip) = densityClass switch
        {
            DensityClass.Compact => (8, 4),
            DensityClass.Comfortable => (24, 12),
            _ => (16, 8),
        };

        return new DensityMetrics(
            DipScale.ToPixels(gapDip, dpi),
            DipScale.ToPixels(insetDip, dpi),
            DipScale.ToPixels(MinSizeDip, dpi));
    }

    /// <summary>控件最小边长（DIP）：与密度档无关（V3：控件外框尺寸不随档变）。</summary>
    private const int MinSizeDip = 32;
}
