using System;
using MathematicalAlgorithms.Geometry;

namespace MathematicalAlgorithms.Continuum;

/// <summary>
/// 冲击波包与方向权重：闭式叠加的纯函数，供世界层逐事件求和。
/// <para><c>Ψ(r,t) = exp(-r/λa)·exp(-(t-tk)/τ)·cos((t-tk-r/c)/τ)</c>，<c>t-tk ≥ r/c</c> 才到达；
/// 衰减长度 <c>λa = c·τ</c> 与阻尼时间同源，避免两个手感常数。</para>
/// </summary>
public static class ShockWave
{
    /// <summary>波包相位：未到达返回 0；近场由调用方做 <c>rMin</c> 截断。</summary>
    public static double PacketPsi(double r, double dt, double waveSpeed, double dampingSeconds)
    {
        if (!(waveSpeed > 0) || !(dampingSeconds > 0) || !(r >= 0) || !(dt >= 0)) return 0;
        double travel = r / waveSpeed;
        if (dt < travel) return 0;
        double lambdaA = waveSpeed * dampingSeconds;
        return Math.Exp(-r / lambdaA)
               * Math.Exp(-dt / dampingSeconds)
               * Math.Cos((dt - travel) / dampingSeconds);
    }

    /// <summary>
    /// 方向权重 <c>1 + (1-ν)·(r̂·n̂)²</c>：各向异性系数由泊松比给出，不再是手调常量。
    /// <para>沿弹道更强、横向较弱；<c>ν=0</c> 时退化为 <c>1+(r̂·n̂)²</c>。</para>
    /// </summary>
    public static double DirectionalWeight(double rx, double ry, double rz, double nx, double ny, double nz, double poisson)
    {
        double rl = Math.Sqrt(rx * rx + ry * ry + rz * rz);
        double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (rl <= 1e-12 || nl <= 1e-12) return 1.0;
        double dot = (rx * nx + ry * ny + rz * nz) / (rl * nl);
        double axial = 1.0 - poisson;
        if (axial < 0) axial = 0;
        return 1.0 + axial * dot * dot;
    }

    /// <summary>
    /// 球面扩散应力标量 <c>J = F·W / (2πr²)</c>（kgf/cm²）。
    /// <para>仅作为应变构造的输入量；损伤本身经 <see cref="StrainStress"/> 与 <see cref="Damage"/> 求出。</para>
    /// </summary>
    public static double RadialStress(double forceKgf, double directionalWeight, double radiusSq)
    {
        double r2 = radiusSq > 1e-12 ? radiusSq : 1e-12;
        return forceKgf * directionalWeight / (2.0 * Math.PI * r2);
    }

    /// <summary>由应力标量构造径向主导的应变张量（用于应力功）：<c>ε = (J/E)·(r̂⊗r̂)</c> 的球谐近似。</summary>
    public static Tensor3 RadialStrain(in Vec3d direction, double scalarStrain)
    {
        Vec3d n = direction.Normalized();
        return new Tensor3(
            scalarStrain * n.X * n.X,
            scalarStrain * n.Y * n.Y,
            scalarStrain * n.Z * n.Z,
            scalarStrain * n.X * n.Y,
            scalarStrain * n.X * n.Z,
            scalarStrain * n.Y * n.Z);
    }
}
