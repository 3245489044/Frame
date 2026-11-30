namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 刚体碰撞查询端口：只回答「该 1cm 整数格是否实体」。
/// <para>宿主以统一实体判据实现（Card 侧 = <c>SubstanceQuery.SolidCm</c>），
/// 积分器不依赖任何世界状态类型。</para>
/// </summary>
public interface IRigidWorld
{
    bool Solid(int xi, int yi, int zi);
}

/// <summary>刚体一步状态：位姿、线/角速度、主惯量对角项、睡眠计时。</summary>
public readonly record struct RigidState(
    Vec3d PositionCm,
    Quat Rotation,
    Vec3d LinearVelocityCmS,
    Vec3d AngularVelocityRadS,
    Vec3d InertiaDiagKgCm2,
    double SleepTimerS,
    bool Awake);

/// <summary>刚体一步输入：重力、阻尼、睡眠阈值、地面、块半径与子步位移上限。</summary>
public readonly record struct RigidStepInput(
    double DtSeconds,
    double GravityCmPerSec2,
    double LinearDampingPerSec,
    double AngularDampingPerSec,
    double SleepSpeedCmS,
    double SleepHoldSeconds,
    double GroundYcm,
    double RadiusCm,
    double MaxSubstepCm = 8.0);

/// <summary>
/// 6DOF 刚体一步积分 + 子步扫掠碰撞 + 地面接触 + 睡眠判据。纯函数、无分配、无宿主类型。
/// <para>重力按 <paramref name="RigidStepInput.GravityCmPerSec2"/> 的正值向下施加；
/// 睡眠速度为「质心速度 + 角速度贡献」的折算值 <c>|v| + |ω|·R</c>。</para>
/// <para>碰撞：单步位移按 <see cref="RigidStepInput.MaxSubstepCm"/> 拆子步，每子步用
/// 「块心 + 三轴半径探针」的球近似对 <see cref="IRigidWorld"/> 做扫掠；命中则二分回退到
/// 最后一个自由位置并消去主轴法向速度，杜绝碎块穿透薄墙。</para>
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

    private const double InvSqrt3 = 0.5773502691896258;

    /// <summary>碰撞探针皮肤（cm）：贴合面不判碰，避免贴地时误报「已嵌入」。</summary>
    private const double ProbeSkinCm = 0.5;

    /// <summary>无碰撞世界：只做地面接触的退化路径。</summary>
    private readonly struct NoWorld : IRigidWorld
    {
        public bool Solid(int xi, int yi, int zi) => false;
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
        double floor = input.GroundYcm + radius;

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

            if (radius > 0 && Blocked(world, from, radius, v))
            {
                // 已嵌在实体里（初值异常）：允许移动脱离，不再反复回退。
                pos = to;
            }
            else if (radius > 0 && Blocked(world, to, radius, v))
            {
                // 沿本子步回退到最后一个自由位置，再消去主轴法向速度。
                double lo = 0.0;
                double hi = 1.0;
                for (int i = 0; i < WallSearchIterations; i++)
                {
                    double mid = 0.5 * (lo + hi);
                    var sample = from + (to - from) * mid;
                    if (Blocked(world, sample, radius, v)) hi = mid;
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
            }
        }

        double metric = v.Length + omega.Length * radius;
        double timer;
        bool awake;
        if (metric <= input.SleepSpeedCmS)
        {
            timer = state.SleepTimerS + dt;
            if (timer >= Math.Max(0, input.SleepHoldSeconds))
            {
                return new RigidState(pos, q, Vec3d.Zero, Vec3d.Zero,
                    state.InertiaDiagKgCm2, timer, false);
            }

            awake = true;
        }
        else
        {
            timer = 0;
            awake = true;
        }

        return new RigidState(pos, q, v, omega, state.InertiaDiagKgCm2, timer, awake);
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
    /// 块体的球近似碰撞探针：块心格 + 沿运动方向的 ±R（按速度符号选朝向）+ 对角探针。
    /// <para>只探「将要进入」的一侧；半径留 <see cref="ProbeSkinCm"/> 皮肤，
    /// 避免贴合地面时把相切的实体格误判成已嵌墙。</para>
    /// </summary>
    private static bool Blocked<TWorld>(TWorld world, in Vec3d center, double radius, in Vec3d velocity)
        where TWorld : struct, IRigidWorld
    {
        int cx = (int)Math.Floor(center.X);
        int cy = (int)Math.Floor(center.Y);
        int cz = (int)Math.Floor(center.Z);
        if (world.Solid(cx, cy, cz)) return true;

        double r = radius - ProbeSkinCm;
        if (r <= 0) return false;

        int sx = Math.Sign(velocity.X);
        int sy = Math.Sign(velocity.Y);
        int sz = Math.Sign(velocity.Z);
        if (sx == 0 && sy == 0 && sz == 0) return false;

        if (sx != 0 && world.Solid((int)Math.Floor(center.X + sx * r), cy, cz)) return true;
        if (sy != 0 && world.Solid(cx, (int)Math.Floor(center.Y + sy * r), cz)) return true;
        if (sz != 0 && world.Solid(cx, cy, (int)Math.Floor(center.Z + sz * r))) return true;

        double d = r * InvSqrt3;
        if (d <= 0) return false;

        int px = (int)Math.Floor(center.X + sx * d);
        int py = (int)Math.Floor(center.Y + sy * d);
        int pz = (int)Math.Floor(center.Z + sz * d);

        if (sx != 0 && sy != 0 && world.Solid(px, py, cz)) return true;
        if (sx != 0 && sz != 0 && world.Solid(px, cy, pz)) return true;
        if (sy != 0 && sz != 0 && world.Solid(cx, py, pz)) return true;
        if (sx != 0 && sy != 0 && sz != 0 && world.Solid(px, py, pz)) return true;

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
