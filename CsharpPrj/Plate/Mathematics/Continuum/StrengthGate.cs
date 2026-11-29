namespace MathematicalAlgorithms.Continuum;

/// <summary>
/// 强度阈值下的标量代数：足印、承压应力、允许应力、支撑比、附着步数。
/// <para>唯一口径：调用方不再各写 <c>Math.Max(1e-6, …)</c>、<c>(carried+mass)/area</c>、
/// <c>strength*factor</c> 或 <c>ceil(load/cohesion)</c>。比较保留旧实现的「非大于即通过」语义。</para>
/// </summary>
public static class StrengthGate
{
    /// <summary>足印下限（cm²），避免零面积把支撑比放大成除零。</summary>
    public const double MinFootprint = 1e-6;

    /// <summary>水平足印 = <c>max(MinFootprint, sizeX*sizeZ)</c>。</summary>
    public static double Footprint(double sizeX, double sizeZ) => Math.Max(MinFootprint, sizeX * sizeZ);

    /// <summary>支撑应力 =（上方已承载 + 本构件自重）/ 接触面积；面积 ≤0 返回 +∞。</summary>
    public static double Stress(double carried, double selfMass, double contactArea) =>
        contactArea > 0 ? (carried + selfMass) / contactArea : double.PositiveInfinity;

    /// <summary>允许应力 = 构件强度 × 安全系数。</summary>
    public static double Allowed(double strength, double safetyFactor) => strength * safetyFactor;

    /// <summary>通过判据 = <c>!(stress &gt; allowed)</c>，与旧「大于则拒绝」逐位一致。</summary>
    public static bool Passes(double stress, double allowed) => !(stress > allowed);

    /// <summary>承重判据 = 强度为正且荷载不超过强度。</summary>
    public static bool Holds(double load, double strength) => strength > 0 && !(load > strength);

    /// <summary>支撑比判据 = <c>!(supportArea &lt; minRatio*footprint)</c>。</summary>
    public static bool MeetsSupportRatio(double supportArea, double footprint, double minRatio) =>
        !(supportArea < minRatio * footprint);

    /// <summary>
    /// 附着横向一步代价 = <c>ceil(load/cohesion)</c>，下限 1；无附着或超上限时返回 <paramref name="cap"/>。
    /// </summary>
    public static int CeilDivide(int load, int cohesion, int cap)
    {
        if (cohesion <= 0) return cap;

        int step = load > 0 ? (load + cohesion - 1) / cohesion : 1;
        if (step < 1) step = 1;
        return step > cap ? cap : step;
    }
}
