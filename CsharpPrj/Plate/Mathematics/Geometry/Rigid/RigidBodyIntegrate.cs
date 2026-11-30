namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 刚体碰撞查询端口：刚体以给定质心摆位时是否与静态实体重叠。
/// <para>形状由宿主决定（Card 侧 = 该块的 16cm 格集，与页渲染同一实体判据），
/// 积分器只做扫掠与解嵌，不依赖任何世界状态类型。</para>
/// </summary>
public interface IRigidWorld
{
    /// <summary>刚体以「质心 + 姿态」摆位时是否与静态实体重叠。</summary>
    bool Overlaps(in Vec3d centerCm, in Quat rotation);
}

/// <summary>刚体一步状态：位姿、线/角速度、主惯量对角项、睡眠计时。</summary>
public readonly record struct RigidState(
    Vec3d PositionCm,
    Quat Rotation,
    Vec3d LinearVelocityCmS,
    Vec3d AngularVelocityRadS,
    Vec3d InertiaDiagKgCm2,
    double SleepTimerS,
    bool Awake)
{
    /// <summary>上一步是否与地面或静态实体接触（睡眠与回注的支撑判据）。</summary>
    public bool Supported { get; init; }
}

/// <summary>刚体一步输入：重力、阻尼、睡眠阈值、地面、块半径/半高与子步位移上限。</summary>
public readonly record struct RigidStepInput(
    double DtSeconds,
    double GravityCmPerSec2,
    double LinearDampingPerSec,
    double AngularDampingPerSec,
    double SleepSpeedCmS,
    double SleepHoldSeconds,
    double GroundYcm,
    double RadiusCm,
    double MaxSubstepCm = 8.0,
    double HalfHeightCm = -1.0,
    bool SkipWallCollision = false);

/// <summary>
/// 6DOF 刚体一步积分 + 子步扫掠碰撞 + 地面接触 + 睡眠判据。纯函数、无分配、无宿主类型。
/// <para>重力按 <paramref name="RigidStepInput.GravityCmPerSec2"/> 的正值向下施加；
/// 睡眠速度为「质心速度 + 角速度贡献」的折算值 <c>|v| + |ω|·R</c>。</para>
/// <para>碰撞：单步位移按 <see cref="RigidStepInput.MaxSubstepCm"/> 拆子步，每子步对
/// <see cref="IRigidWorld.Overlaps"/> 做真实扫掠（终点重叠则二分回退到最后一个自由位置）；
/// 起点已重叠时沿最近轴向解嵌，绝不放行。</para>
/// </summary>
public static class RigidBodyIntegrate
{
    /// <summary>地面接触的水平摩擦（每步乘性）。</summary>
    private const double GroundFriction = 0.6;

    /// <summary>地面接触的角速度阻尼（每步乘性）。</summary>
    private const double GroundAngularDamping = 0.8;

    /// <summary>墙面接触的切向摩擦（每步乘性）。</summary>
    private const double WallFriction = 0.8;

    /// <summary>墙面接触的角速度阻尼（每步乘性）。</summary>
    private const double WallAngularDamping = 0.8;

    /// <summary>子步数硬上限：避免极速下拆出不可控的步数。</summary>
    private const int MaxSubsteps = 64;

    /// <summary>命中后沿子步回退的二分次数（8 次 ≈ 0.4% 子步位移精度）。</summary>
    private const int WallSearchIterations = 8;

    /// <summary>子步位移上限缺省值（cm）：小于最薄墙体（14.4cm）的一半。</summary>
    private const double DefaultMaxSubstepCm = 8.0;

    /// <summary>解嵌时单轴试探的最大距离（cm，约 8 个 16cm 格）。</summary>
    private const double MaxDepenetrationCm = 128.0;

    /// <summary>解嵌试探步长（cm）：先粗后细，最近自由位置优先。</summary>
    private const double DepenetrationStepCm = 2.0;

    /// <summary>无碰撞世界：只做地面接触的退化路径。</summary>
    private readonly struct NoWorld : IRigidWorld
    {
        public bool Overlaps(in Vec3d centerCm, in Quat rotation) => false;
    }

    public static RigidState Step(in RigidState state, in RigidStepInput input) =>
        StepCore(state, input, default(NoWorld));

    /// <summary>带静态世界碰撞的积分：每子步对实体做球近似扫掠。</summary>
    public static RigidState Step<TWorld>(in RigidState state, in RigidStepInput input, TWorld world)
        where TWorld : struct, IRigidWorld =>
        StepCore(state, input, world);

    private static RigidState StepCore<TWorld>(in RigidState state, in RigidStepInput input, TWorld world)
        where TWorld : struct, IRigidWorld
    {
        if (!state.Awake || !(input.DtSeconds > 0)) return state;

        double dt = input.DtSeconds;
        double gravity = input.GravityCmPerSec2;
        double radius = Math.Max(0, input.RadiusCm);
        double halfHeight = input.HalfHeightCm > 0 ? input.HalfHeightCm : radius;
        double floor = input.GroundYcm + halfHeight;

        var v = state.LinearVelocityCmS;
        var omega = state.AngularVelocityRadS;
        double linearDamping = Math.Max(0, input.LinearDampingPerSec);
        double angularDamping = Math.Max(0, input.AngularDampingPerSec);

        // 子步数：用重力后的速度估计本步位移，保证单子步 ≤ MaxSubstepCm。
        double maxSubstep = input.MaxSubstepCm > 0 && double.IsFinite(input.MaxSubstepCm)
            ? input.MaxSubstepCm
            : DefaultMaxSubstepCm;
        var probe = new Vec3d(v.X, v.Y - gravity * dt, v.Z);
        double reach = probe.Length * dt + 0.5 * Math.Abs(gravity) * dt * dt;
        int steps = 1;
        if (reach > maxSubstep)
        {
            double wanted = Math.Ceiling(reach / maxSubstep);
            if (wanted > MaxSubsteps) wanted = MaxSubsteps;
            steps = (int)wanted;
        }

        double h = dt / steps;
        double linScale = 1.0 / (1.0 + linearDamping * h);
        double angScale = 1.0 / (1.0 + angularDamping * h);

        var pos = state.PositionCm;
        var q = state.Rotation;
        bool supported = false;

        for (int step = 0; step < steps; step++)
        {
            v = new Vec3d(v.X, v.Y - gravity * h, v.Z);
            v *= linScale;
            omega *= angScale;

            // q' = q + 0.5·(ω,0)·q·h，再归一化。
            var omegaQ = new Quat(omega.X, omega.Y, omega.Z, 0);
            var dq = Quat.Multiply(omegaQ, q);
            q = new Quat(
                q.X + 0.5 * dq.X * h,
                q.Y + 0.5 * dq.Y * h,
                q.Z + 0.5 * dq.Z * h,
                q.W + 0.5 * dq.W * h);
            q = Normalize(q);

            var from = pos;
            var to = pos + v * h;

            if (input.SkipWallCollision)
            {
                // 出生宽限步：跳过墙响应，让声明面冲量先把块推出坑腔。
                pos = to;
            }
            else if (world.Overlaps(from, q))
            {
                // 已嵌入：解嵌到最近自由位置；解不出来就原地保持，绝不放行穿墙。
                supported = true;
                if (TryDepenetrate(world, from, v, radius, q, out var free))
                {
                    pos = free;
                    v = WallResponse(v);
                    omega *= WallAngularDamping;
                }
            }
            else if (world.Overlaps(to, q))
            {
                // 沿本子步回退到最后一个自由位置，再消去主轴法向速度。
                supported = true;
                double lo = 0.0;
                double hi = 1.0;
                for (int i = 0; i < WallSearchIterations; i++)
                {
                    double mid = 0.5 * (lo + hi);
                    var sample = from + (to - from) * mid;
                    if (world.Overlaps(sample, q)) hi = mid;
                    else lo = mid;
                }

                pos = from + (to - from) * lo;
                v = WallResponse(v);
                omega *= WallAngularDamping;
            }
            else
            {
                pos = to;
            }

            // 地面接触：块心不低于地面 + 半径。
            if (pos.Y < floor)
            {
                pos = new Vec3d(pos.X, floor, pos.Z);
                if (v.Y < 0) v = new Vec3d(v.X, 0, v.Z);
                v = new Vec3d(v.X * GroundFriction, v.Y, v.Z * GroundFriction);
                omega *= GroundAngularDamping;
                supported = true;
            }
        }

        // 睡眠必须「本步有支撑」：半空无接触的块即使瞬速很低也继续积分，
        // 避免在弹道顶点被误判入睡后回注成悬空静止团。
        double metric = v.Length + omega.Length * radius;
        double timer;
        bool awake;
        if (metric <= input.SleepSpeedCmS && supported)
        {
            timer = state.SleepTimerS + dt;
            if (timer >= Math.Max(0, input.SleepHoldSeconds))
            {
                return new RigidState(pos, q, Vec3d.Zero, Vec3d.Zero,
                    state.InertiaDiagKgCm2, timer, false) { Supported = true };
            }

            awake = true;
        }
        else
        {
            timer = 0;
            awake = true;
        }

        return new RigidState(pos, q, v, omega, state.InertiaDiagKgCm2, timer, awake)
        {
            Supported = supported,
        };
    }

    /// <summary>冲量 → 速度：<c>v = J/M</c>，<c>ω = I⁻¹·L</c>（主惯量对角近似）。</summary>
    public static RigidState FromImpulse(in RigidState state, in Vec3d impulseKgCmS,
                                         in Vec3d angularMomentumKgCm2S, double massKg)
    {
        if (!(massKg > 0)) return state;

        var v = impulseKgCmS / massKg;
        var inertia = state.InertiaDiagKgCm2;
        var omega = new Vec3d(
            inertia.X > 1e-12 ? angularMomentumKgCm2S.X / inertia.X : 0,
            inertia.Y > 1e-12 ? angularMomentumKgCm2S.Y / inertia.Y : 0,
            inertia.Z > 1e-12 ? angularMomentumKgCm2S.Z / inertia.Z : 0);

        return state with
        {
            LinearVelocityCmS = v,
            AngularVelocityRadS = omega,
            SleepTimerS = 0,
            Awake = true,
        };
    }

    /// <summary>
    /// 解嵌：从 <paramref name="center"/> 出发，按距离由近到远在六个轴向试探，
    /// 返回最近的无重叠位置。优先向上（碎块堆叠的自然逃逸方向）。
    /// </summary>
    private static bool TryDepenetrate<TWorld>(TWorld world, in Vec3d center, in Vec3d velocity,
                                               double radius, in Quat rotation, out Vec3d free)
        where TWorld : struct, IRigidWorld
    {
        double max = Math.Max(32.0, radius * 2.0 + 16.0);
        if (max > MaxDepenetrationCm) max = MaxDepenetrationCm;

        var horizontal = new Vec3d(velocity.X, 0, velocity.Z);
        double length = horizontal.Length;
        var hdir = length > 1e-9 ? horizontal * (1.0 / length) : new Vec3d(0, 0, 1);

        for (double d = DepenetrationStepCm; d <= max; d += DepenetrationStepCm)
        {
            var candidate = center + new Vec3d(0, d, 0);
            if (!world.Overlaps(candidate, rotation)) { free = candidate; return true; }
            candidate = center + hdir * d;
            if (!world.Overlaps(candidate, rotation)) { free = candidate; return true; }
            candidate = center + new Vec3d(d, 0, 0);
            if (!world.Overlaps(candidate, rotation)) { free = candidate; return true; }
            candidate = center + new Vec3d(-d, 0, 0);
            if (!world.Overlaps(candidate, rotation)) { free = candidate; return true; }
            candidate = center + new Vec3d(0, 0, d);
            if (!world.Overlaps(candidate, rotation)) { free = candidate; return true; }
            candidate = center + new Vec3d(0, 0, -d);
            if (!world.Overlaps(candidate, rotation)) { free = candidate; return true; }
            candidate = center + new Vec3d(0, -d, 0);
            if (!world.Overlaps(candidate, rotation)) { free = candidate; return true; }
        }

        free = center;
        return false;
    }

    /// <summary>墙面响应：主轴法向速度清零，切向按摩擦衰减。</summary>
    private static Vec3d WallResponse(in Vec3d v)
    {
        double ax = Math.Abs(v.X);
        double ay = Math.Abs(v.Y);
        double az = Math.Abs(v.Z);
        if (ay >= ax && ay >= az)
            return new Vec3d(v.X * WallFriction, 0, v.Z * WallFriction);
        if (az >= ax)
            return new Vec3d(v.X * WallFriction, v.Y * WallFriction, 0);
        return new Vec3d(0, v.Y * WallFriction, v.Z * WallFriction);
    }

    private static Quat Normalize(in Quat q)
    {
        double length = q.Length;
        if (!(length > 1e-12)) return Quat.Identity;
        return new Quat(q.X / length, q.Y / length, q.Z / length, q.W / length);
    }
}
