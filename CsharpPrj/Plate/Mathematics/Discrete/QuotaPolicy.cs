using MathematicalAlgorithms.Spatial;

namespace MathematicalAlgorithms.Discrete;

/// <summary>
/// 按层配额：把「一个数（MaxVisibleChunks）」换成「近层保底 + 远层均分」的可复算分配。
/// <para>沿用本仓既有口径：<c>≤ 0 = 不限</c>（与 <see cref="FrameBudget"/>、<c>ResidencyOptions</c> 一致），
/// 因此 <see langword="default"/> 不会退化成「每层 0 块」的静默停机。</para>
/// <para><b>分配算法（唯一）</b>：① 近层取 <c>min(单级上限, NearReserve, 总预算)</c>；② 余下预算在其余层**等权**均分，
/// 除不尽的余数按<b>层号升序</b>每层 +1（等权下最大余数法即此式，无字典/哈希参与）；③ 每层再夹单级上限。</para>
/// <para><b>守恒与差额</b>：无单级上限触顶时 <c>Σ == MaxVisibleChunks</c>；触顶时 <c>Σ &lt; MaxVisibleChunks</c>，
/// 差额全部留在<b>未分配池</b>（<see cref="Unallocated"/> 可见），不隐式回填到任何层 —— 回填须调用方显式发起。</para>
/// <para>本类型不含「各层格点总数」输入（那是几何量，由 L1 按级给出）；因此 <c>Σ ≤ min(总预算, 层数 × 单级上限)</c>
/// 是它对容量关系的全部承诺。</para>
/// </summary>
public readonly record struct QuotaPolicy(int MaxVisibleChunks, int NearReserveChunks, int MaxPerLevel, int MaxLevel)
{
    /// <summary>02 §5.1 的建议档：总预算 256、近层保底 160、单级上限 96、级数上限 10。</summary>
    public static QuotaPolicy Default => new(256, 160, 96, 10);

    /// <summary>单级上限的实际生效值（<c>MaxPerLevel ≤ 0</c> ⇒ 不设上限）。</summary>
    public int EffectivePerLevelCap
        => MaxPerLevel > 0 ? MaxPerLevel : (MaxVisibleChunks > 0 ? MaxVisibleChunks : int.MaxValue);

    /// <summary>
    /// 第 <paramref name="level"/> 级的额度；级号越界 ⇒ 0（不抛：调用方按「没有该级」使用）。
    /// </summary>
    public int QuotaFor(int level, int levelCount)
    {
        EnsureValid();

        int levels = EffectiveLevels(levelCount);
        if (level < 0 || level >= levels)
            return 0;

        int cap = EffectivePerLevelCap;
        if (MaxVisibleChunks <= 0)
            return cap;

        int budget = MaxVisibleChunks;
        if (levels == 1)
            return Math.Min(cap, budget);

        // 近层额度 = max(保底, 均分)，再夹上限与总预算：保底不得把近层压到均分以下。
        int baseShareAll = budget / levels;
        int near = Math.Min(Math.Min(cap, Math.Max(NearReserveChunks, baseShareAll)), budget);
        if (level == 0)
            return near;

        int rest = budget - near;
        int farLevels = levels - 1;
        int baseShare = rest / farLevels;
        int remainder = rest - baseShare * farLevels;

        // 余数按层号升序各 +1：level=1 拿第一个余数，依此类推（等权最大余数法的确定形式）。
        int share = baseShare + (level - 1 < remainder ? 1 : 0);
        return Math.Min(cap, share);
    }

    /// <summary>全部分配额之和（与逐层 <see cref="QuotaFor"/> 同源，O(级数) ≤ 13）。</summary>
    public int TotalQuota(int levelCount)
    {
        EnsureValid();
        int levels = EffectiveLevels(levelCount);
        long total = 0;
        for (int level = 0; level < levels; level++)
            total += QuotaFor(level, levels);
        return (int)Math.Min(total, int.MaxValue);
    }

    /// <summary>
    /// 未分配池：<c>MaxVisibleChunks − TotalQuota</c>（不限档恒 0）。
    /// <para>只有单级上限触顶时才 &gt; 0；它是把「差额留在哪层」这个问题变成可见数字的唯一出口。</para>
    /// </summary>
    public int Unallocated(int levelCount)
    {
        EnsureValid();
        if (MaxVisibleChunks <= 0)
            return 0;
        return Math.Max(0, MaxVisibleChunks - TotalQuota(levelCount));
    }

    private int EffectiveLevels(int levelCount)
        => Math.Min(Math.Max(levelCount, 1), MaxLevel + 1);

    private void EnsureValid()
    {
        if (MaxLevel < 0)
            throw new InvalidOperationException($"QuotaPolicy.MaxLevel 必须 ≥ 0，实际 {MaxLevel}");
        if (NearReserveChunks < 0)
            throw new InvalidOperationException($"QuotaPolicy.NearReserveChunks 必须 ≥ 0，实际 {NearReserveChunks}");
    }
}

/// <summary>
/// 准入键：<c>(ε_px, 平面距离, 地址)</c> 的全序（02 §5.1）。
/// <para>序定义：<b>屏幕误差大者在前</b>（越大越该粗化，先进入按层的粗化决策）→ 同误差按平面距离升序 →
/// 同距离按 <see cref="Address"/> 升序。三项全序 ⇒ 「同距未定义」不可能出现（02 §7.2）。</para>
/// <para><b>配额耗尽的落选顺序</b>：按本序升序保留前 N，序尾即落选者（N = 该层 <see cref="QuotaPolicy.QuotaFor"/>）。</para>
/// <para><c>ε_px</c> 由 01 的误差函数给出，本类型只存值、不重算公式。</para>
/// </summary>
public readonly record struct AdmissionKey(float ErrorPx, float PlanarDistanceCm, long Address)
    : IComparable<AdmissionKey>
{
    public int CompareTo(AdmissionKey other)
    {
        int byError = other.ErrorPx.CompareTo(ErrorPx);
        if (byError != 0) return byError;

        int byDistance = PlanarDistanceCm.CompareTo(other.PlanarDistanceCm);
        if (byDistance != 0) return byDistance;

        return Address.CompareTo(other.Address);
    }
}

/// <summary>
/// 按层的链路预算合成（02 §5.2）：<c>budget(level) = base / (1 + level)</c>（近层优先）。
/// <para>不新建预算类型：直接产出现有 <see cref="FrameBudget"/>，其「≤ 0 = 不限」归一化与净积压公式全部继承。
/// 除法结果向下取整并夹到 ≥ 1 —— 否则深层会把「有限额度」算成 0，被 <see cref="FrameBudget"/> 误读成「不限」。</para>
/// </summary>
public static class LevelBudgets
{
    /// <summary>把总预算按级摊薄；<paramref name="level"/> 必须 ≥ 0（0 = 总预算原值）。</summary>
    public static FrameBudget ForLevel(in FrameBudget total, int level)
    {
        if (level < 0)
            throw new ArgumentOutOfRangeException(nameof(level), level, "级号必须 ≥ 0");

        int divisor = 1 + level;
        return new FrameBudget(
            Divide(total.ResidentEntersPerRound, divisor),
            Divide(total.SectionBuildsPerFrame, divisor),
            Divide(total.MeshSubmitsPerFrame, divisor),
            Divide(total.MeshCommitsPerFrame, divisor),
            Divide(total.MeshBuildMilliseconds, divisor));
    }

    private static int Divide(int value, int divisor)
        => value == int.MaxValue ? value : Math.Max(1, value / divisor);

    private static double Divide(double value, int divisor)
        => double.IsPositiveInfinity(value) ? value : Math.Max(double.Epsilon, value / divisor);
}
