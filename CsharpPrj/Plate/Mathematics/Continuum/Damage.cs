namespace MathematicalAlgorithms.Continuum;

/// <summary>
/// 损伤累积：纯「应力功 / 容量」函数，输出 D ∈ [0,1]。
/// <para>本类不认识材质、方块 ID 或强度表；容量由调用方从材质声明传入。
/// 只有正功累积，卸载不回落（损伤不可逆）。</para>
/// </summary>
public static class Damage
{
    /// <summary>
    /// 累积损伤：<c>D' = clamp(D + max(w,0)/capacity, 0, 1)</c>。
    /// </summary>
    /// <param name="previous">既有损伤 ∈ [0,1]。</param>
    /// <param name="work">本次应力功（与容量同单位）。负值视为 0。</param>
    /// <param name="capacity">损伤容量（必须为有限正数），由材质声明给出。</param>
    public static double Accumulate(double previous, double work, double capacity)
    {
        if (!double.IsFinite(previous))
            throw new ArgumentOutOfRangeException(nameof(previous), previous, "既有损伤必须是有限值");
        if (!(capacity > 0.0) || !double.IsFinite(capacity))
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "损伤容量必须是有限正数");
        if (!double.IsFinite(work))
            throw new ArgumentOutOfRangeException(nameof(work), work, "应力功必须是有限值");

        double next = work > 0.0 ? previous + work / capacity : previous;
        if (next < 0.0)
            return 0.0;
        return next > 1.0 ? 1.0 : next;
    }
}
