namespace MathematicalAlgorithms.Geometry;

/// <summary>刚体一步状态：位姿、线/角速度、主惯量对角项、睡眠计时。</summary>
public readonly record struct RigidState(
    Vec3d PositionCm,
    Quat Rotation,
    Vec3d LinearVelocityCmS,
    Vec3d AngularVelocityRadS,
    Vec3d InertiaDiagKgCm2,
    double SleepTimerS,
    bool Awake);

/// <summary>刚体一步输入：重力、阻尼、睡眠阈值、地面与块半径。</summary>
public readonly record struct RigidStepInput(
    double DtSeconds,
    double GravityCmPerSec2,
    double LinearDampingPerSec,
    double AngularDampingPerSec,
    double SleepSpeedCmS,
    double SleepHoldSeconds,
    double GroundYcm,
    double RadiusCm);

/// <summary>
/// 6DOF 刚体一步积分 + 地面接触 + 睡眠判据。纯函数、无分配、无宿主类型。
/// <para>重力按 <paramref name="RigidStepInput.GravityCmPerSec2"/> 的正值向下施加；
/// 睡眠速度为「质心速度 + 角速度贡献」的折算值 <c>|v| + |ω|·R</c>。</para>
/// </summary>
public static class RigidBodyIntegrate
{
    /// <summary>地面接触的水平摩擦（每步乘性）。</summary>
    private const double GroundFriction = 0.6;

    /// <summary>地面接触的角速度阻尼（每步乘性）。</summary>
    private const double GroundAngularDamping = 0.8;

    public static RigidState Step(in RigidState state, in RigidStepInput input)
    {
        if (!state.Awake || !(input.DtSeconds > 0)) return state;

        double dt = input.DtSeconds;

        var v = state.LinearVelocityCmS;
        v = new Vec3d(v.X, v.Y - input.GravityCmPerSec2 * dt, v.Z);
        v *= 1.0 / (1.0 + Math.Max(0, input.LinearDampingPerSec) * dt);

        var omega = state.AngularVelocityRadS;
        omega *= 1.0 / (1.0 + Math.Max(0, input.AngularDampingPerSec) * dt);

        var pos = state.PositionCm + v * dt;

        // q' = q + 0.5·(ω,0)·q·dt，再归一化。
        var q = state.Rotation;
        var omegaQ = new Quat(omega.X, omega.Y, omega.Z, 0);
        var dq = Quat.Multiply(omegaQ, q);
        q = new Quat(
            q.X + 0.5 * dq.X * dt,
            q.Y + 0.5 * dq.Y * dt,
            q.Z + 0.5 * dq.Z * dt,
            q.W + 0.5 * dq.W * dt);
        q = Normalize(q);

        // 地面接触：块心不低于地面 + 半径。
        double floor = input.GroundYcm + input.RadiusCm;
        if (pos.Y < floor)
        {
            pos = new Vec3d(pos.X, floor, pos.Z);
            if (v.Y < 0) v = new Vec3d(v.X, 0, v.Z);
            v = new Vec3d(v.X * GroundFriction, v.Y, v.Z * GroundFriction);
            omega *= GroundAngularDamping;
        }

        double metric = v.Length + omega.Length * Math.Max(0, input.RadiusCm);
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

    private static Quat Normalize(in Quat q)
    {
        double length = q.Length;
        if (!(length > 1e-12)) return Quat.Identity;
        return new Quat(q.X / length, q.Y / length, q.Z / length, q.W / length);
    }
}
