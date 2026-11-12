#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Policies;

/// <summary>信息密度档（LY4）：只选择节奏表里的一组值，不参与几何算法。</summary>
public enum DensityClass
{
    /// <summary>紧凑：gap/inset 各取 8 DIP。</summary>
    Compact,

    /// <summary>常规：gap/inset 各取 12 DIP。</summary>
    Regular,

    /// <summary>宽松：gap/inset 各取 16 DIP。</summary>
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
    /// <para>表值均为 DIP 字面量，落 px 只经 <see cref="DipScale"/>；档位本身不改变几何算法。</para>
    /// </summary>
    public static DensityMetrics Resolve(DensityClass densityClass, int dpi)
    {
        var (gapDip, insetDip, minSizeDip) = densityClass switch
        {
            DensityClass.Compact => (8, 8, 24),
            DensityClass.Comfortable => (16, 16, 32),
            _ => (12, 12, 28),
        };

        return new DensityMetrics(
            DipScale.ToPixels(gapDip, dpi),
            DipScale.ToPixels(insetDip, dpi),
            DipScale.ToPixels(minSizeDip, dpi));
    }
}
