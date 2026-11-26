namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 落点探针：由静止姿态下的格集派生。
/// <para><paramref name="OffsetYCm"/> 是格心相对簇中心的高度偏移（决定列扫描起点），
/// <paramref name="BottomOffsetCm"/> 是该格底面相对簇中心的高度偏移（决定接触高度）；两者不互为换算。</para>
/// </summary>
public readonly record struct LandingProbe(
    double OffsetXCm,
    double OffsetYCm,
    double OffsetZCm,
    double BottomOffsetCm);

/// <summary>
/// 落点策略：重力、探针扫描深度、收敛容差、最长时间、迭代上限。全部数值由声明面注入。
/// <para>文档 §3.3 的 <c>StepCm</c> / <c>AlignMinExtentUp</c> 未纳入：中心扫掠已废弃（步长无消费方），
/// 姿态选择属姿态层，不属落点求解。</para>
/// </summary>
public readonly record struct LandingPolicy(
    int GravityCm,
    int SupportDepthCm,
    double ToleranceCm,
    double MaxTime,
    int Iterations);

public enum LandingReason
{
    /// <summary>存在支撑且收敛到一致落点。</summary>
    Contact,

    /// <summary>最低探针组中任一列无支撑（跨洞即落，不再由洞沿托住）。</summary>
    NoSupport,

    /// <summary>迭代用尽或重采样不一致。</summary>
    NonConvergent,

    /// <summary>起点落在实体内（或以该点为接触点会穿模）。</summary>
    StartBlocked,

    /// <summary>落点时刻超过最长时间。</summary>
    Timeout,
}

public readonly record struct LandingResult(
    LandingReason Reason,
    double T,
    double CenterX,
    double CenterY,
    double CenterZ,
    double SupportY)
{
    public bool IsContact => Reason == LandingReason.Contact;
}

/// <summary>
/// 落点接触内核：只认底面最低探针组的列支撑，不使用中心点扫掠。
/// <para>规则：任一最低探针列无支撑 ⇒ <see cref="LandingReason.NoSupport"/>；收敛后按最终 (center,t) 重采样复核，
/// 偏差超容差或某个探针支撑高于自身底面 ⇒ <see cref="LandingReason.NonConvergent"/>；
/// 起点在实体内 ⇒ <see cref="LandingReason.StartBlocked"/>（擦墙不产生接触，H2）。</para>
/// </summary>
public static class FootprintLanding
{
    public static LandingResult Solve(
        ReadOnlySpan<LandingProbe> probes,
        in LandingPolicy policy,
        double sx,
        double sy,
        double sz,
        double vx,
        double vy,
        double vz,
        SupportProbe support,
        Func<double, double, double, bool> solidAt)
    {
        ArgumentNullException.ThrowIfNull(support);
        ArgumentNullException.ThrowIfNull(solidAt);
        Validate(probes, policy, sx, sy, sz, vx, vy, vz);

        if (solidAt(sx, sy, sz))
            return new LandingResult(LandingReason.StartBlocked, 0, sx, sy, sz, 0);

        double minBottom = double.PositiveInfinity;
        foreach (var probe in probes)
        {
            if (probe.BottomOffsetCm < minBottom) minBottom = probe.BottomOffsetCm;
        }

        double tolerance = policy.ToleranceCm;
        double speed = Math.Sqrt(vx * vx + vy * vy + vz * vz);
        double t = 0;
        double supportY = 0;
        bool converged = false;

        for (int i = 0; i < policy.Iterations; i++)
        {
            double cx = sx + vx * t;
            double cy = sy + vy * t - 0.5 * policy.GravityCm * t * t;
            double cz = sz + vz * t;

            if (!TrySampleFootprint(probes, minBottom, tolerance, policy.SupportDepthCm, support, cx, cy, cz, out supportY))
                return new LandingResult(LandingReason.NoSupport, t, cx, cy, cz, 0);

            double bottom = cy + minBottom;
            if (bottom < supportY - tolerance)
                return new LandingResult(LandingReason.StartBlocked, t, cx, cy, cz, supportY);
            if (bottom <= supportY + tolerance)
            {
                converged = true;
                break;
            }

            // 从当前 (位置, 速度) 求下一段落时间：用 t 时刻的竖直速度，避免以初始速度反复解同一根导致振荡。
            double verticalVelocity = vy - policy.GravityCm * t;
            double delta = SolveLanding(bottom, verticalVelocity, supportY, policy.GravityCm);
            if (!double.IsFinite(delta))
                return new LandingResult(LandingReason.NoSupport, t, cx, cy, cz, 0);

            double next = t + delta;
            if (next > policy.MaxTime)
            {
                return new LandingResult(
                    LandingReason.Timeout,
                    next,
                    sx + vx * next,
                    sy + vy * next - 0.5 * policy.GravityCm * next * next,
                    sz + vz * next,
                    supportY);
            }

            bool settled = delta * speed <= tolerance;
            t = next;
            if (settled)
            {
                converged = true;
                break;
            }
        }

        double fx = sx + vx * t;
        double fy = sy + vy * t - 0.5 * policy.GravityCm * t * t;
        double fz = sz + vz * t;

        if (!converged)
            return new LandingResult(LandingReason.NonConvergent, t, fx, fy, fz, supportY);

        // 收敛后按最终 (center,t) 重取全部最低探针支撑：偏差超容差即不可信。
        if (!TrySampleFootprint(probes, minBottom, tolerance, policy.SupportDepthCm, support, fx, fy, fz, out double resampled))
            return new LandingResult(LandingReason.NoSupport, t, fx, fy, fz, 0);
        if (Math.Abs(resampled - supportY) > tolerance)
            return new LandingResult(LandingReason.NonConvergent, t, fx, fy, fz, supportY);

        // 任何探针的支撑高于自身底面 ⇒ 该姿态会穿进支撑体。
        foreach (var probe in probes)
        {
            if (Math.Abs(probe.BottomOffsetCm - minBottom) > tolerance) continue;
            int? column = support(fx + probe.OffsetXCm, fz + probe.OffsetZCm, fy + probe.OffsetYCm, policy.SupportDepthCm);
            if (column is null)
                return new LandingResult(LandingReason.NoSupport, t, fx, fy, fz, 0);
            if (column.Value > fy + probe.BottomOffsetCm + tolerance)
                return new LandingResult(LandingReason.NonConvergent, t, fx, fy, fz, supportY);
        }

        return new LandingResult(LandingReason.Contact, t, fx, fy, fz, supportY);
    }

    /// <summary>底面自 <paramref name="bottomY"/> 出发、初速 <paramref name="vy"/>，落到 <paramref name="floorY"/> 的最早正时刻。</summary>
    private static double SolveLanding(double bottomY, double vy, double floorY, double gravity)
    {
        if (bottomY <= floorY) return 0;

        double a = 0.5 * gravity;
        double b = -vy;
        double c = floorY - bottomY;
        double discriminant = b * b - 4 * a * c;
        if (discriminant < 0) return double.PositiveInfinity;

        double root = Math.Sqrt(discriminant);
        double t1 = (-b + root) / (2 * a);
        double t2 = (-b - root) / (2 * a);
        double best = double.PositiveInfinity;
        if (t1 > 0 && t1 < best) best = t1;
        if (t2 > 0 && t2 < best) best = t2;
        return best;
    }

    private static bool TrySampleFootprint(
        ReadOnlySpan<LandingProbe> probes,
        double minBottom,
        double tolerance,
        int depthCm,
        SupportProbe support,
        double cx,
        double cy,
        double cz,
        out double supportY)
    {
        supportY = double.NegativeInfinity;
        foreach (var probe in probes)
        {
            if (Math.Abs(probe.BottomOffsetCm - minBottom) > tolerance) continue;

            int? column = support(cx + probe.OffsetXCm, cz + probe.OffsetZCm, cy + probe.OffsetYCm, depthCm);
            if (column is null) return false;
            if (column.Value > supportY) supportY = column.Value;
        }

        return true;
    }

    private static void Validate(
        ReadOnlySpan<LandingProbe> probes,
        in LandingPolicy policy,
        double sx,
        double sy,
        double sz,
        double vx,
        double vy,
        double vz)
    {
        if (probes.Length == 0)
            throw new ArgumentException("探针集不能为空", nameof(probes));
        if (policy.GravityCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.GravityCm, "重力必须为正");
        if (policy.SupportDepthCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.SupportDepthCm, "探针扫描深度必须为正");
        if (!(policy.ToleranceCm > 0))
            throw new ArgumentOutOfRangeException(nameof(policy), policy.ToleranceCm, "收敛容差必须为正");
        if (!(policy.MaxTime > 0))
            throw new ArgumentOutOfRangeException(nameof(policy), policy.MaxTime, "最长时间必须为正");
        if (policy.Iterations < 1)
            throw new ArgumentOutOfRangeException(nameof(policy), policy.Iterations, "迭代上限必须 ≥ 1");

        if (!double.IsFinite(sx) || !double.IsFinite(sy) || !double.IsFinite(sz))
            throw new ArgumentOutOfRangeException(nameof(sx), $"起点必须是有限数：({sx},{sy},{sz})");
        if (!double.IsFinite(vx) || !double.IsFinite(vy) || !double.IsFinite(vz))
            throw new ArgumentOutOfRangeException(nameof(vx), $"速度必须是有限数：({vx},{vy},{vz})");

        foreach (var probe in probes)
        {
            if (!double.IsFinite(probe.OffsetXCm) || !double.IsFinite(probe.OffsetYCm) ||
                !double.IsFinite(probe.OffsetZCm) || !double.IsFinite(probe.BottomOffsetCm))
                throw new ArgumentOutOfRangeException(nameof(probes), "探针偏移必须是有限数");
        }
    }
}
