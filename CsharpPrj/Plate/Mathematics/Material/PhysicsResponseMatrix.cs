#nullable enable

using System;

namespace MathematicalAlgorithms.Material;

/// <summary>
/// 物理派生量（6 个独立物理轴）：质量密度、摩擦、回弹、内聚、粘度、破坏能量。
/// <para>与渲染宏观量（density/rgb）无关：两者都是同一份微观材质的派生视图，
/// 各自有独立的响应行，不共享列语义。</para>
/// </summary>
public readonly struct MaterialPhysics
{
    /// <summary>相对质量密度（水≈1；空气=0）。非负。</summary>
    public readonly float Density;

    /// <summary>接触摩擦系数（0..1）。</summary>
    public readonly float Friction;

    /// <summary>碰撞回弹系数（0..1）。</summary>
    public readonly float Restitution;

    /// <summary>结构内聚强度（非负；越高越不易失稳）。</summary>
    public readonly float Cohesion;

    /// <summary>流体粘性（非负；非流体为 0）。</summary>
    public readonly float Viscosity;

    /// <summary>破坏所需能量阈值（非负；0 = 不可撞碎/无需能量）。</summary>
    public readonly float BreakEnergy;

    public MaterialPhysics(
        float density, float friction, float restitution,
        float cohesion, float viscosity, float breakEnergy)
    {
        Density = density;
        Friction = friction;
        Restitution = restitution;
        Cohesion = cohesion;
        Viscosity = viscosity;
        BreakEnergy = breakEnergy;
    }

    public bool Equals(in MaterialPhysics other) =>
        Density == other.Density && Friction == other.Friction && Restitution == other.Restitution &&
        Cohesion == other.Cohesion && Viscosity == other.Viscosity && BreakEnergy == other.BreakEnergy;
}

/// <summary>
/// 微观材质 → 物理派生量的<b>唯一</b>响应矩阵：6 行 × (7 轴 + bias)。
/// <para>行序固定 = <see cref="MaterialPhysics"/> 字段序；轴序 = m,b,f,v,e0,e1,e2（与 <see cref="MaterialResponseMatrix"/> 同轴）。
/// 组合律复用 <see cref="MaterialMicro.Lerp"/>：先按 blend 做凸组合，再逐行求值。
/// 连续量可混合；<b>solid/liquid 拓扑不在本矩阵内</b>（由节点规则给，blend 不影响）。</para>
/// <para>钳位规则唯一：density/cohesion/viscosity/breakEnergy ≥ 0，friction/restitution ∈ [0,1]。
/// 缺权重/长度不符 ⇒ 构造即抛（不静默补零）。</para>
/// </summary>
public sealed class PhysicsResponseMatrix
{
    /// <summary>输出行数（density/friction/restitution/cohesion/viscosity/break_energy）。</summary>
    public const int RowCount = 6;

    /// <summary>微观轴数（m,b,f,v,e0,e1,e2）。</summary>
    public const int AxisCount = 7;

    /// <summary>每行占位：7 个轴权重 + 1 个 bias（末位）。</summary>
    public const int Stride = AxisCount + 1;

    /// <summary>权重总长（6 行 × 8）。</summary>
    public const int WeightCount = RowCount * Stride;

    /// <summary>混合权重满量（<c>VoxelValue.Blend</c> 的字节满量）。</summary>
    public const byte BlendMax = 255;

    private readonly float[] _weights;

    public PhysicsResponseMatrix(ReadOnlySpan<float> weights)
    {
        if (weights.Length != WeightCount)
            throw new ArgumentException(
                $"物理响应矩阵权重长度须为 {WeightCount}（{RowCount} 行 × ({AxisCount} 轴 + bias)），实际 {weights.Length}",
                nameof(weights));

        _weights = weights.ToArray();
    }

    /// <summary>权重快照（[row][axis|bias] 展平）；诊断/对拍用。</summary>
    public float[] CopyWeights() => (float[])_weights.Clone();

    /// <summary>单个微观材质 → 物理量。</summary>
    public MaterialPhysics Evaluate(in MaterialMicro micro)
    {
        Span<float> x = stackalloc float[AxisCount];
        x[0] = micro.M;
        x[1] = micro.B;
        x[2] = micro.F;
        x[3] = micro.V;
        x[4] = micro.E0;
        x[5] = micro.E1;
        x[6] = micro.E2;

        return new MaterialPhysics(
            NonNegative(Row(0, x)),
            UnitInterval(Row(1, x)),
            UnitInterval(Row(2, x)),
            NonNegative(Row(3, x)),
            NonNegative(Row(4, x)),
            NonNegative(Row(5, x)));
    }

    /// <summary>
    /// 两个节点材质按 <paramref name="blend"/> 凸组合后求值（<see cref="VoxelBlend"/> 唯一入口）。
    /// <para>blend=0 或两侧相同 ⇒ 直接取 <paramref name="a"/>（与单材质路径逐位一致）。</para>
    /// </summary>
    public MaterialPhysics Evaluate(in MaterialMicro a, in MaterialMicro b, byte blend)
    {
        if (blend == 0 || a.Equals(b)) return Evaluate(a);
        return Evaluate(MaterialMicro.Lerp(a, b, blend / (float)BlendMax));
    }

    private float Row(int row, ReadOnlySpan<float> x)
    {
        var offset = row * Stride;
        var sum = _weights[offset + AxisCount]; // bias
        for (var i = 0; i < AxisCount; i++)
            sum += _weights[offset + i] * x[i];
        return sum;
    }

    private static float NonNegative(float value) => value > 0f ? value : 0f;

    private static float UnitInterval(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);
}
