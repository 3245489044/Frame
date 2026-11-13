#nullable enable

using System;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Atmosphere;

/// <summary>
/// 每 chunk 一组 L=2 球谐辐照探针（9 × Vec3 = 27 floats = 108 B）。
///
/// <para><b>约定表（唯一常量来源；烘焙端与消费端必须引用本表，禁止各写一套）</b></para>
/// <list type="bullet">
/// <item>坐标：右手系、Y 为天顶；下标与 <see cref="Vec3"/> 的 X/Y/Z 一一对应。</item>
/// <item>阶序：C0 常量；C1∝y、C2∝z、C3∝x；C4∝xy、C5∝yz、C6∝(3y²−1)、C7∝xz、C8∝(x²−z²)。</item>
/// <item>C0 的口径：直接存 l=0 辐照常量项（即 c00·Y00 的乘积），不存正交系数。
/// l=0 在旋转下不变，故 <see cref="ShRotation9"/> 的该块恒为 1；求值走短路
/// （<see cref="IsConstant"/>）而不乘 1/√(4π)，保证 L=0 回退与旧常量逐位相等。</item>
/// <item>归一化：C1..C8 是正交归一球谐系数，归一化常量由 <see cref="L1Norm"/> /
/// <see cref="L2CrossNorm"/> / <see cref="L2SaddleNorm"/> / <see cref="L2QuadNorm"/> 唯一给出。</item>
/// </list>
///
/// <para>命名空间内不含渲染/载体类型，可被烘焙端、消费端与测试三方共同引用。</para>
/// </summary>
public struct SphericalHarmonicsL2
{
    /// <summary>系数个数（l=0 一个 + l=1 三个 + l=2 五个）。</summary>
    public const int CoefficientCount = 9;

    /// <summary>每系数通道数（RGB）。</summary>
    public const int ChannelCount = 3;

    /// <summary>每探针字节数：9 × 3 × float = 108 B。</summary>
    public const int BytesPerProbe = CoefficientCount * ChannelCount * sizeof(float);

    // ---- 基函数归一化常量（数学定义推导，不得手填小数） ----

    /// <summary>l=1 基函数归一化：√(3/4π)。</summary>
    public static readonly float L1Norm = MathF.Sqrt(3f / (4f * MathF.PI));

    /// <summary>l=2 交叉项归一化：½√(15/π)（xy / yz / xz 共用）。</summary>
    public static readonly float L2CrossNorm = 0.5f * MathF.Sqrt(15f / MathF.PI);

    /// <summary>l=2 鞍形项归一化：¼√(5/π)（3y²−1）。</summary>
    public static readonly float L2SaddleNorm = 0.25f * MathF.Sqrt(5f / MathF.PI);

    /// <summary>l=2 四极项归一化：¼√(15/π)（x²−z²）。</summary>
    public static readonly float L2QuadNorm = 0.25f * MathF.Sqrt(15f / MathF.PI);

    // ---- 旧路径常量（与 ChunkMeshShader 的 Ambient * (0.65 + 0.35 * n.y) 同一来源；
    //      本类是该公式在 CPU 侧的唯一实现，HLSL 侧改造时须引用同一取值） ----

    /// <summary>天光常量项系数（旧路径 0.65）。</summary>
    public const float AmbientFloor = 0.65f;

    /// <summary>天光方向项系数（旧路径 0.35）。</summary>
    public const float AmbientTilt = 0.35f;

    /// <summary>l=0 辐照常量项（旋转不变）。</summary>
    public Vec3 C0;

    /// <summary>l=1 ∝ y。</summary>
    public Vec3 C1;

    /// <summary>l=1 ∝ z。</summary>
    public Vec3 C2;

    /// <summary>l=1 ∝ x。</summary>
    public Vec3 C3;

    /// <summary>l=2 ∝ xy。</summary>
    public Vec3 C4;

    /// <summary>l=2 ∝ yz。</summary>
    public Vec3 C5;

    /// <summary>l=2 ∝ 3y²−1。</summary>
    public Vec3 C6;

    /// <summary>l=2 ∝ xz。</summary>
    public Vec3 C7;

    /// <summary>l=2 ∝ x²−z²。</summary>
    public Vec3 C8;

    /// <summary>
    /// 仅常量项（C1..C8 全零）：求值走短路，直接返回 <see cref="C0"/>。
    /// <para>这是 L=0 回退的判据载体（结构事实，非调用方叙述）。</para>
    /// </summary>
    public readonly bool IsConstant
        => IsZero(C1) && IsZero(C2) && IsZero(C3)
        && IsZero(C4) && IsZero(C5) && IsZero(C6) && IsZero(C7) && IsZero(C8);

    /// <summary>
    /// 9 个基函数在单位方向 <paramref name="n"/> 上的取值（次序与 C0..C8 一致）。
    /// <para>烘焙端与消费端共用本表；下标 0 的基函数恒为 1（对应已折算进 C0 的常量项）。</para>
    /// </summary>
    public static void Basis(in Vec3 n, Span<float> basis)
    {
        if (basis.Length < CoefficientCount)
            throw new ArgumentException("basis 长度不足 9", nameof(basis));

        float x = n.X;
        float y = n.Y;
        float z = n.Z;

        basis[0] = 1f;
        basis[1] = L1Norm * y;
        basis[2] = L1Norm * z;
        basis[3] = L1Norm * x;
        basis[4] = L2CrossNorm * x * y;
        basis[5] = L2CrossNorm * y * z;
        basis[6] = L2SaddleNorm * (3f * y * y - 1f);
        basis[7] = L2CrossNorm * x * z;
        basis[8] = L2QuadNorm * (x * x - z * z);
    }

    /// <summary>
    /// 求辐照：<c>C0 + Σ_{i≥1} C_i · B_i(n)</c>。
    /// <para><paramref name="n"/> 必须是单位向量（调用方已归一化；本方法不做开方）。</para>
    /// <para>常量项短路：C1..C8 全零时不进入基函数分支，逐位返回 <see cref="C0"/>。</para>
    /// </summary>
    public readonly Vec3 Evaluate(in Vec3 n)
    {
        if (IsConstant)
            return C0;

        float x = n.X;
        float y = n.Y;
        float z = n.Z;

        return C0
            + C1 * (L1Norm * y)
            + C2 * (L1Norm * z)
            + C3 * (L1Norm * x)
            + C4 * (L2CrossNorm * x * y)
            + C5 * (L2CrossNorm * y * z)
            + C6 * (L2SaddleNorm * (3f * y * y - 1f))
            + C7 * (L2CrossNorm * x * z)
            + C8 * (L2QuadNorm * (x * x - z * z));
    }

    /// <summary>
    /// 旧路径标量环境光 <c>ambient * (0.65 + 0.35 * n.y)</c> 的解析投影。
    /// <para>系数由积分 <c>c_i = ∫ f(n) B_i(n) dΩ</c> 推导：C0 = 0.65·A（常量项口径），
    /// C1 = 0.35·A / L1Norm，其余为零；求值恒等于旧公式（相差不超过 1 ULP）。</para>
    /// </summary>
    public static SphericalHarmonicsL2 Ambient(float ambient)
    {
        var sh = default(SphericalHarmonicsL2);
        float floor = AmbientFloor * ambient;
        float tilt = AmbientTilt * ambient / L1Norm;

        sh.C0 = new Vec3(floor, floor, floor);
        sh.C1 = new Vec3(tilt, tilt, tilt);
        return sh;
    }

    /// <summary>
    /// 常量入射辐亮度 <paramref name="radiance"/> 的投影（朗伯面辐照 = π·辐亮度），只有 l=0 非零。
    /// <para>观测方向与入射方向同域（单位向量），不做立体角归一化。</para>
    /// </summary>
    public static SphericalHarmonicsL2 ProjectUniform(in Vec3 radiance)
    {
        var sh = default(SphericalHarmonicsL2);
        sh.C0 = radiance * MathF.PI;
        return sh;
    }

    /// <summary>
    /// L=0 截断：清零 C1..C8，保留常量项。
    /// <para>回退保护：<c>TruncateToL0(Ambient(A)).Evaluate(n)</c> 与旧常量项 <c>0.65f * A</c> 逐位相等。</para>
    /// </summary>
    public readonly SphericalHarmonicsL2 TruncateToL0()
    {
        var result = this;
        result.C1 = default;
        result.C2 = default;
        result.C3 = default;
        result.C4 = default;
        result.C5 = default;
        result.C6 = default;
        result.C7 = default;
        result.C8 = default;
        return result;
    }

    private static bool IsZero(in Vec3 v) => v.X == 0f && v.Y == 0f && v.Z == 0f;
}
