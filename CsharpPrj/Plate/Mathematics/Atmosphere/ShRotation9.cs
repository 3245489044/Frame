#nullable enable

using System;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Atmosphere;

/// <summary>
/// L=2 球谐系数的旋转（9×9 矩阵 = 81 floats = 324 B）。
///
/// <para><b>语义</b>：<c>Apply(c)</c> 返回「把辐照场按参数旋转 A 重参数化」后的系数，
/// 即新场 <c>f'(n) = f(A·n)</c>。太阳方向从 <paramref name="from"/> 变到 <paramref name="to"/> 时
/// <see cref="FromTo"/> 直接给出所需矩阵（内部取 A 为 to→from 的旋转），无需重新积分。</para>
///
/// <para><b>块结构</b>（行=输出下标 j，列=输入下标 i，<c>c'_j = Σ_i M[j,i]·c_i</c>）：</para>
/// <list type="bullet">
/// <item>l=0：恒等（常量项旋转不变）。</item>
/// <item>l=1：<c>M[j,i] = v_i · (A·v_j)</c>，v₁=ŷ、v₂=ẑ、v₃=x̂。</item>
/// <item>l=2：<c>M[j,i] = ⟨T_i, A·T_j·Aᵀ⟩_F / ⟨T_j, T_j⟩_F</c>，T 为无迹对称张量
/// （xy / yz / 3y²−1 / xz / x²−z² 的二次型矩阵）。</item>
/// </list>
/// <para>上述两式都只在单位正交基下成立，故 M 正交：<c>M·Mᵀ = I</c>（判据 3 的结构载体）。</para>
/// </summary>
public sealed class ShRotation9
{
    /// <summary>矩阵阶数 (L+1)²。</summary>
    public const int Order = 9;

    /// <summary>矩阵字节数：81 × float = 324 B。</summary>
    public const int Bytes = Order * Order * sizeof(float);

    private readonly float[] _m;

    private ShRotation9(float[] values) => _m = values;

    /// <summary>按「输出行、输入列」读取矩阵元。</summary>
    public float this[int row, int column] => _m[row * Order + column];

    /// <summary>恒等旋转（M = I）。</summary>
    public static ShRotation9 Identity { get; } = FromArgumentRotation(Mat3.Identity);

    /// <summary>
    /// 构造「把在 <paramref name="from"/> 方向的辐照特征搬到 <paramref name="to"/>」的系数矩阵。
    /// <para>退化输入（零向量）返回恒等，由调用方在探针层显式记账，不在数学层静默改值。</para>
    /// </summary>
    public static ShRotation9 FromTo(Vec3 from, Vec3 to)
        => FromArgumentRotation(Mat3.Between(to, from));

    /// <summary>太阳方向旋转：以天顶（+Y）为烘焙基准，转到当前太阳方向。</summary>
    public static ShRotation9 FromSunDirection(Vec3 sun) => FromTo(Vec3.Up, sun);

    /// <summary>绕 <paramref name="axis"/> 旋转 <paramref name="radians"/> 的系数矩阵（判据 3/5 的构造入口）。
    /// <para>角度取 double：float 的 2π 本身带 1.7e-7 弧度误差，会让 360° 回归超出 1e-6 判据。</para>
    /// </summary>
    public static ShRotation9 FromAxisAngle(Vec3 axis, double radians)
        => FromArgumentRotation(Mat3.Rotation(axis, radians));

    /// <summary>逐通道做 <c>c' = M·c</c>（27 次 9 元点积）。l=0 块为恒等，常量项原值穿出。</summary>
    public SphericalHarmonicsL2 Apply(in SphericalHarmonicsL2 source)
    {
        Span<float> input = stackalloc float[SphericalHarmonicsL2.CoefficientCount * SphericalHarmonicsL2.ChannelCount];
        Span<float> output = stackalloc float[SphericalHarmonicsL2.CoefficientCount * SphericalHarmonicsL2.ChannelCount];

        Store(input, 0, source.C0);
        Store(input, 1, source.C1);
        Store(input, 2, source.C2);
        Store(input, 3, source.C3);
        Store(input, 4, source.C4);
        Store(input, 5, source.C5);
        Store(input, 6, source.C6);
        Store(input, 7, source.C7);
        Store(input, 8, source.C8);

        for (var channel = 0; channel < SphericalHarmonicsL2.ChannelCount; channel++)
        for (var row = 0; row < Order; row++)
        {
            var sum = 0f;
            for (var column = 0; column < Order; column++)
                sum += _m[row * Order + column] * input[column * SphericalHarmonicsL2.ChannelCount + channel];
            output[row * SphericalHarmonicsL2.ChannelCount + channel] = sum;
        }

        return new SphericalHarmonicsL2
        {
            C0 = Load(output, 0),
            C1 = Load(output, 1),
            C2 = Load(output, 2),
            C3 = Load(output, 3),
            C4 = Load(output, 4),
            C5 = Load(output, 5),
            C6 = Load(output, 6),
            C7 = Load(output, 7),
            C8 = Load(output, 8),
        };
    }

    /// <summary>转置（正交矩阵的逆）。</summary>
    public ShRotation9 Transpose()
    {
        var transposed = new float[Order * Order];
        for (var row = 0; row < Order; row++)
        for (var column = 0; column < Order; column++)
            transposed[row * Order + column] = _m[column * Order + row];
        return new ShRotation9(transposed);
    }

    /// <summary>结构判据：<c>M·Mᵀ − I</c> 的逐元误差不超过 <paramref name="tolerance"/>。</summary>
    public bool IsOrthonormal(float tolerance)
    {
        for (var row = 0; row < Order; row++)
        for (var column = 0; column < Order; column++)
        {
            double sum = 0.0;
            for (var k = 0; k < Order; k++)
                sum += (double)_m[row * Order + k] * _m[column * Order + k];

            var expected = row == column ? 1.0 : 0.0;
            if (Math.Abs(sum - expected) > tolerance)
                return false;
        }

        return true;
    }

    /// <summary>
    /// 标定 L=2 旋转群的 Lipschitz 常数：<c>k = max_axis ‖M(δ·a) − I‖_F / δ</c>。
    /// <para>Frobenius 是 2-范数上界，故对单位系数向量有 <c>‖c_t − c_{t−1}‖ ≤ k·‖Δsun‖</c>。
    /// 轴取 Fibonacci 球采样（判据 5 的标定方法）。</para>
    /// </summary>
    public static float MeasureLipschitz(double step, int axisSamples)
    {
        if (step <= 0.0) throw new ArgumentOutOfRangeException(nameof(step));
        if (axisSamples <= 0) throw new ArgumentOutOfRangeException(nameof(axisSamples));

        var worst = 0f;
        for (var i = 0; i < axisSamples; i++)
        {
            var rotation = FromAxisAngle(FibonacciAxis(i, axisSamples), step);

            double sum = 0.0;
            for (var row = 0; row < Order; row++)
            for (var column = 0; column < Order; column++)
            {
                var expected = row == column ? 1.0 : 0.0;
                var difference = rotation._m[row * Order + column] - expected;
                sum += difference * difference;
            }

            var candidate = (float)(Math.Sqrt(sum) / step);
            if (candidate > worst) worst = candidate;
        }

        return worst;
    }

    private static ShRotation9 FromArgumentRotation(in Mat3 a)
    {
        var m = new float[Order * Order];
        m[0] = 1f;

        // l=1：下标 1..3 ↔ y / z / x
        Span<Vec3> axes = stackalloc Vec3[3];
        axes[0] = Vec3.Up;
        axes[1] = Vec3.Forward;
        axes[2] = Vec3.Right;

        for (var j = 0; j < 3; j++)
        {
            var rotated = a.MulDouble(axes[j]);
            for (var i = 0; i < 3; i++)
                m[(j + 1) * Order + (i + 1)] = (float)DotDouble(axes[i], rotated);
        }

        // l=2：下标 4..8 ↔ xy / yz / 3y²−1 / xz / x²−z²
        // 各基函数归一化不同（k2 / k2 / k3 / k2 / k4），块元必须带 a_i/a_j 比值：
        // M[j,i] = (a_i/a_j)·⟨T_i, A·T_j·Aᵀ⟩_F / ⟨T_j, T_j⟩_F。
        ReadOnlySpan<float> scales =
        [
            SphericalHarmonicsL2.L2CrossNorm,
            SphericalHarmonicsL2.L2CrossNorm,
            SphericalHarmonicsL2.L2SaddleNorm,
            SphericalHarmonicsL2.L2CrossNorm,
            SphericalHarmonicsL2.L2QuadNorm,
        ];

        Span<Sym3> tensors = stackalloc Sym3[5];
        tensors[0] = Sym3.CrossXY;
        tensors[1] = Sym3.CrossYZ;
        tensors[2] = Sym3.Saddle;
        tensors[3] = Sym3.CrossXZ;
        tensors[4] = Sym3.Quad;

        for (var j = 0; j < 5; j++)
        {
            var rotated = tensors[j].Conjugate(a);
            var norm = tensors[j].Frobenius(tensors[j]);
            for (var i = 0; i < 5; i++)
                m[(j + 4) * Order + (i + 4)] =
                    (float)(scales[i] * tensors[i].Frobenius(rotated) / (scales[j] * norm));
        }

        return new ShRotation9(m);
    }

    private static Vec3 FibonacciAxis(int index, int count)
    {
        var goldenAngle = Math.PI * (3.0 - Math.Sqrt(5.0));
        var y = 1.0 - 2.0 * ((index + 0.5) / count);
        var radius = Math.Sqrt(Math.Max(0.0, 1.0 - y * y));
        var phi = index * goldenAngle;
        return new Vec3((float)(Math.Cos(phi) * radius), (float)y, (float)(Math.Sin(phi) * radius));
    }

    private static void Store(Span<float> target, int index, in Vec3 value)
    {
        target[index * 3] = value.X;
        target[index * 3 + 1] = value.Y;
        target[index * 3 + 2] = value.Z;
    }

    private static Vec3 Load(ReadOnlySpan<float> source, int index)
        => new(source[index * 3], source[index * 3 + 1], source[index * 3 + 2]);

    private static double DotDouble(in Vec3 axis, (double X, double Y, double Z) value)
        => axis.X * value.X + axis.Y * value.Y + axis.Z * value.Z;

    /// <summary>3×3 旋转矩阵（内部用 double 构造，避免 9×9 旋转链在 float 乘法里累积误差）。</summary>
    private readonly struct Mat3
    {
        private readonly double _m11, _m12, _m13, _m21, _m22, _m23, _m31, _m32, _m33;

        private Mat3(
            double m11, double m12, double m13,
            double m21, double m22, double m23,
            double m31, double m32, double m33)
        {
            _m11 = m11; _m12 = m12; _m13 = m13;
            _m21 = m21; _m22 = m22; _m23 = m23;
            _m31 = m31; _m32 = m32; _m33 = m33;
        }

        public static Mat3 Identity => new(1, 0, 0, 0, 1, 0, 0, 0, 1);

        public double this[int row, int column] => (row, column) switch
        {
            (0, 0) => _m11, (0, 1) => _m12, (0, 2) => _m13,
            (1, 0) => _m21, (1, 1) => _m22, (1, 2) => _m23,
            (2, 0) => _m31, (2, 1) => _m32,
            _ => _m33,
        };

        /// <summary>轴角旋转（右手系、Rodrigues）。零轴返回恒等。</summary>
        public static Mat3 Rotation(Vec3 axis, double radians)
        {
            var length = Math.Sqrt(
                (double)axis.X * axis.X + (double)axis.Y * axis.Y + (double)axis.Z * axis.Z);
            if (length < 1e-12) return Identity;

            var x = axis.X / length;
            var y = axis.Y / length;
            var z = axis.Z / length;
            var c = Math.Cos(radians);
            var s = Math.Sin(radians);
            var t = 1.0 - c;

            return new Mat3(
                t * x * x + c, t * x * y - s * z, t * x * z + s * y,
                t * x * y + s * z, t * y * y + c, t * y * z - s * x,
                t * x * z - s * y, t * y * z + s * x, t * z * z + c);
        }

        /// <summary>把 <paramref name="from"/> 转到 <paramref name="to"/> 的最短旋转（含反平行分支）。</summary>
        public static Mat3 Between(Vec3 from, Vec3 to)
        {
            var f = from.Normalized();
            var g = to.Normalized();
            if ((f.X == 0f && f.Y == 0f && f.Z == 0f) || (g.X == 0f && g.Y == 0f && g.Z == 0f))
                return Identity;

            var mu = (double)f.X * g.X + (double)f.Y * g.Y + (double)f.Z * g.Z;
            mu = Math.Clamp(mu, -1.0, 1.0);
            if (mu >= 1.0 - 1e-12) return Identity;

            var cross = Vec3.Cross(f, g);
            var sine = Math.Sqrt((double)cross.X * cross.X + (double)cross.Y * cross.Y + (double)cross.Z * cross.Z);

            if (sine < 1e-6)
            {
                // 反平行：任取与 f 正交的轴，转角 π。
                var helper = Math.Abs(f.X) < 0.9f ? Vec3.Right : Vec3.Up;
                return Rotation(Vec3.Cross(f, helper), Math.PI);
            }

            return Rotation(cross, Math.Acos(mu));
        }

        /// <summary>double 精度的矩阵-向量乘（矩阵元到 float 只做一次舍入）。</summary>
        public (double X, double Y, double Z) MulDouble(in Vec3 v) => (
            _m11 * v.X + _m12 * v.Y + _m13 * v.Z,
            _m21 * v.X + _m22 * v.Y + _m23 * v.Z,
            _m31 * v.X + _m32 * v.Y + _m33 * v.Z);
    }

    /// <summary>无迹对称张量（二次型矩阵的 6 个独立分量），用于 l=2 块的共轭投影。</summary>
    private readonly struct Sym3
    {
        private readonly double _xx, _yy, _zz, _xy, _yz, _xz;

        private Sym3(double xx, double yy, double zz, double xy, double yz, double xz)
        {
            _xx = xx; _yy = yy; _zz = zz;
            _xy = xy; _yz = yz; _xz = xz;
        }

        /// <summary>xy：½(e_x⊗e_y + e_y⊗e_x)。</summary>
        public static Sym3 CrossXY => new(0, 0, 0, 0.5, 0, 0);

        /// <summary>yz：½(e_y⊗e_z + e_z⊗e_y)。</summary>
        public static Sym3 CrossYZ => new(0, 0, 0, 0, 0.5, 0);

        /// <summary>3y²−1：3·e_y⊗e_y − I。</summary>
        public static Sym3 Saddle => new(-1, 2, -1, 0, 0, 0);

        /// <summary>xz：½(e_x⊗e_z + e_z⊗e_x)。</summary>
        public static Sym3 CrossXZ => new(0, 0, 0, 0, 0, 0.5);

        /// <summary>x²−z²：e_x⊗e_x − e_z⊗e_z。</summary>
        public static Sym3 Quad => new(1, 0, -1, 0, 0, 0);

        /// <summary>Frobenius 内积（非对角项计两次）。</summary>
        public double Frobenius(in Sym3 other)
            => _xx * other._xx + _yy * other._yy + _zz * other._zz
             + 2.0 * (_xy * other._xy + _yz * other._yz + _xz * other._xz);

        /// <summary><c>A·T·Aᵀ</c>：<c>(A T Aᵀ)_{ab} = A_{ac}·A_{bd}·T_{cd}</c>。</summary>
        public Sym3 Conjugate(in Mat3 a)
        {
            Span<double> tensor = stackalloc double[9];
            for (var r = 0; r < 3; r++)
            for (var c = 0; c < 3; c++)
                tensor[r * 3 + c] = At(r, c);

            Span<double> conjugated = stackalloc double[9];
            for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
            {
                double sum = 0.0;
                for (var c = 0; c < 3; c++)
                for (var d = 0; d < 3; d++)
                    sum += a[i, c] * a[j, d] * tensor[c * 3 + d];
                conjugated[i * 3 + j] = sum;
            }

            return new Sym3(
                conjugated[0], conjugated[4], conjugated[8],
                conjugated[1], conjugated[5], conjugated[2]);
        }

        private double At(int row, int column)
        {
            if (row > column) (row, column) = (column, row);
            return (row, column) switch
            {
                (0, 0) => _xx,
                (1, 1) => _yy,
                (2, 2) => _zz,
                (0, 1) => _xy,
                (1, 2) => _yz,
                _ => _xz,
            };
        }
    }
}
