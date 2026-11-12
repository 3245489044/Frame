#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Geometry;

namespace Modules.Frameworks.LayoutKernel.Policies;

/// <summary>单轴约束种类（LY1）：比例 / 固定 DIP。最小、最大与双权重为正交修饰量，不改变种类。</summary>
public enum AxisConstraintKind
{
    /// <summary>比例：尺寸 = 截断(比例 × 父轴长)，与既有 <see cref="ProportionalBandPolicy.Nominal"/> 逐位一致。</summary>
    Ratio,

    /// <summary>固定：尺寸 = DIP→px(固定值)，与父轴长无关。</summary>
    FixedDip,
}

/// <summary>
/// 单轴约束（LY1 轴约束代数的唯一输入）：把「比例 / 固定 / 最小 / 最大 / 回收权重 / 吸收权重」
/// 收在一个值里，尺寸求解只经 <see cref="AxisConstraintPolicy"/>，禁止调用点各自做乘法或取整。
/// </summary>
public readonly struct AxisConstraint
{
    private AxisConstraint(
        AxisConstraintKind kind,
        float ratio,
        int fixedDip,
        int minDip,
        int maxDip,
        int shrinkWeight,
        int growWeight)
    {
        Kind = kind;
        Ratio = ratio;
        FixedDip = fixedDip;
        MinDip = minDip;
        MaxDip = maxDip;
        ShrinkWeight = shrinkWeight;
        GrowWeight = growWeight;
    }

    public AxisConstraintKind Kind { get; }

    /// <summary>比例分量（仅 <see cref="AxisConstraintKind.Ratio"/> 有效）。</summary>
    public float Ratio { get; }

    /// <summary>固定分量（仅 <see cref="AxisConstraintKind.FixedDip"/> 有效）。</summary>
    public int FixedDip { get; }

    /// <summary>下限（DIP）：0 = 无下界。</summary>
    public int MinDip { get; }

    /// <summary>上限（DIP）：0 = 无上界。</summary>
    public int MaxDip { get; }

    /// <summary>超额回收权重：0 = 刚性（不参与回收）。</summary>
    public int ShrinkWeight { get; }

    /// <summary>富余吸收权重：0 = 不吸收。</summary>
    public int GrowWeight { get; }

    public static AxisConstraint FromRatio(float ratio, int minDip, int shrinkWeight, int growWeight)
        => new(AxisConstraintKind.Ratio, ratio, 0, minDip, 0, shrinkWeight, growWeight);

    public static AxisConstraint FromRatio(float ratio, int minDip, int maxDip, int shrinkWeight, int growWeight)
        => new(AxisConstraintKind.Ratio, ratio, 0, minDip, maxDip, shrinkWeight, growWeight);

    public static AxisConstraint FromFixedDip(int fixedDip, int minDip, int shrinkWeight, int growWeight)
        => new(AxisConstraintKind.FixedDip, 0f, fixedDip, minDip, 0, shrinkWeight, growWeight);
}

/// <summary>
/// 轴约束代数（LY1）：尺寸求解、下界钳制、回收/吸收资格判定的**唯一**实现。
/// <para>取整语义与旧实现逐位一致（比例截断、DIP→px 走 <see cref="DipScale"/>），
/// 因此以 Canvas 规则接入时输出逐值不变。</para>
/// </summary>
public static class AxisConstraintPolicy
{
    /// <summary>比例 → 物理尺寸的唯一截断口径（与迁移前逐位一致）。</summary>
    public static int Nominal(float ratio, int extent) => (int)(ratio * extent);

    /// <summary>名义尺寸：比例按父轴长截断；固定按 DIP→px。</summary>
    public static int ResolveNominal(in AxisConstraint constraint, int parentExtent, int dpi)
        => constraint.Kind switch
        {
            AxisConstraintKind.FixedDip => DipScale.ToPixels(constraint.FixedDip, dpi),
            _ => Nominal(constraint.Ratio, parentExtent),
        };

    /// <summary>下界（物理 px）：只做 DIP→px，不再加内容内衬（内衬由宿主唯一扣减层负责）。</summary>
    public static int ResolveMin(in AxisConstraint constraint, int dpi)
        => DipScale.ToPixels(constraint.MinDip, dpi);

    /// <summary>上界（物理 px）：0 = 无上界。</summary>
    public static int ResolveMax(in AxisConstraint constraint, int dpi)
        => constraint.MaxDip > 0 ? DipScale.ToPixels(constraint.MaxDip, dpi) : int.MaxValue;

    /// <summary>下界钳制（等价 <c>Math.Max</c>，保留命名以标明语义）。</summary>
    public static int ApplyMinimum(int nominal, int minPx) => Math.Max(nominal, minPx);

    /// <summary>上界钳制；无上界时原值返回。</summary>
    public static int ApplyMaximum(int size, int maxPx) => Math.Min(size, maxPx);

    /// <summary>该轴是否可让出空间（参与超额回收）。</summary>
    public static bool CanShrink(in AxisConstraint constraint) => constraint.ShrinkWeight > 0;

    /// <summary>该轴是否可吸收富余。</summary>
    public static bool CanGrow(in AxisConstraint constraint) => constraint.GrowWeight > 0;
}
