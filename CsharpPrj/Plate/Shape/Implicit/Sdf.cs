namespace PlateShape.Implicit;

/// <summary>隐式基本体类型。参数含义见 <see cref="SdfField"/>。</summary>
public enum PrimKind
{
    Sphere = 0,
    Ellipsoid = 1,
    Capsule = 2,
    RoundedBox = 3,

    /// <summary>
    /// 2D 轮廓沿 z 挤出（P0=轮廓起始点索引，P1=点数，P2=半深度）。
    /// <para>
    /// 这是 L1「轮廓反解」接进 L2 的接口：眼裂、唇线、眉线这类**不是初等曲面**的形状，
    /// 只有把实测轮廓点直接喂进场里才做得出杏仁两角；用椭球近似永远是个圆窟窿。
    /// </para>
    /// </summary>
    Prism = 4,
}

/// <summary>
/// 累积算子。列表按顺序折叠：<c>d = fold(d, s_i, op_i)</c>。
/// 减法不是「另一个物体」，而是「从已经累积的体里挖掉」，所以它必须排在它要挖的对象之后。
/// </summary>
public enum BlendOp
{
    Union = 0,
    SmoothUnion = 1,
    Subtract = 2,
    SmoothSubtract = 3,
    Intersect = 4,
}

/// <summary>一个有符号距离基本体。P0..P5 按 <see cref="PrimKind"/> 解释。</summary>
public struct Prim
{
    public PrimKind Kind;
    public BlendOp Op;
    public int Label;
    public double K;
    public double Cx;
    public double Cy;
    public double Cz;

    /// <summary>
    /// Sphere: P0=r；Ellipsoid: P0,P1,P2=半轴；Capsule: P0,P1,P2=端点相对中心的偏移, P3=r；
    /// RoundedBox: P0,P1,P2=半尺寸, P3=圆角；Prism: P0=轮廓起始索引, P1=点数, P2=半深度。
    /// </summary>
    public double P0, P1, P2, P3, P4, P5;
}

/// <summary>
/// 隐式场：一串基本体按顺序折叠成一个距离场。
/// <para>
/// 这是 L2 的核心表达力，也是「眼睑围住眼球」唯一可行的做法：闭合壳并排永远只能「鼓或吞」，
/// 而「球 ∩ 眼裂棱柱」一次就把可见区切成杏仁形，边界正好落在两张面的交线上——没有缝、没有浮起。
/// </para>
/// <para>
/// 距离用近似值（椭球用 IQ 的缩放近似、圆角盒用 clamp 近似）：等值面提取只关心**符号与过零点位置**，
/// 近似距离在窄带内的一阶误差会由牛顿投影修正，不必付精确 SDF 的代价。
/// </para>
/// </summary>
public sealed class SdfField
{
    private readonly Prim[] _prims;
    private readonly double[] _contour;

    /// <param name="prims">基本体列表，按顺序折叠。</param>
    /// <param name="contour">2D 轮廓点表（扁平 x,y），供 <see cref="PrimKind.Prism"/> 引用。</param>
    public SdfField(Prim[] prims, double[]? contour = null)
    {
        if (prims == null || prims.Length == 0)
        {
            throw new ArgumentException("隐式场至少需要一个基本体");
        }

        _prims = prims;
        _contour = contour ?? Array.Empty<double>();
    }

    public int Count => _prims.Length;

    public double Distance(double x, double y, double z) => Distance(x, y, z, out _);

    /// <summary>
    /// 求值，并回报**主导基本体**的材质标签（取 |d_i| 最小的非减法基本体）。
    /// 材质分区由此而来：不是靠独立几何层，而是靠「这个点离哪个体最近」。
    /// </summary>
    public double Distance(double x, double y, double z, out int label)
    {
        double d = double.PositiveInfinity;
        double bestAbs = double.MaxValue;
        int bestLabel = -1;

        for (int i = 0; i < _prims.Length; i++)
        {
            ref readonly Prim p = ref _prims[i];
            double s = Evaluate(in p, x, y, z);

            bool subtractive = p.Op == BlendOp.Subtract || p.Op == BlendOp.SmoothSubtract;
            if (!subtractive)
            {
                double abs = Math.Abs(s);
                if (abs < bestAbs)
                {
                    bestAbs = abs;
                    bestLabel = p.Label;
                }
            }

            d = double.IsPositiveInfinity(d) ? s : Fold(d, s, p.Op, p.K);
        }

        label = bestLabel;
        return d;
    }

    /// <summary>
    /// 中心差分梯度，**已除以 2h**，即返回的近似是真实梯度 ∇d（距离场里 |∇d|≈1）。
    /// <para>
    /// 这个除法不是细节：调用方用 <c>x -= f·g/|g|²</c> 做牛顿投影时，若 g 还是「差分原始值」，
    /// 步长会被放大 1/(2h) 倍——h=4.4 mm 时就是 114 倍，一步从表面飞出几十厘米。
    /// 曾经踩过：球 r=50 mm 的顶点被推到 |p|=3.5 m。
    /// </para>
    /// </summary>
    public void Gradient(double x, double y, double z, double h, out double gx, out double gy, out double gz)
    {
        double inv = 1.0 / (2.0 * h);
        gx = (Distance(x + h, y, z) - Distance(x - h, y, z)) * inv;
        gy = (Distance(x, y + h, z) - Distance(x, y - h, z)) * inv;
        gz = (Distance(x, y, z + h) - Distance(x, y, z - h)) * inv;
    }

    private static double Fold(double a, double b, BlendOp op, double k)
    {
        switch (op)
        {
            case BlendOp.Union:
                return Math.Min(a, b);
            case BlendOp.SmoothUnion:
                return SmoothMin(a, b, k);
            case BlendOp.Subtract:
                return Math.Max(a, -b);
            case BlendOp.SmoothSubtract:
                return SmoothMax(a, -b, k);
            case BlendOp.Intersect:
                return Math.Max(a, b);
            default:
                throw new ArgumentException($"未知算子 {(int)op}");
        }
    }

    /// <summary>多项式平滑最小；k→0 时退化为 min，k 越大过渡带越宽（读起来越「长在一起」）。</summary>
    private static double SmoothMin(double a, double b, double k)
    {
        if (k <= 0)
        {
            return Math.Min(a, b);
        }

        double h = Math.Clamp(0.5 + (0.5 * (b - a) / k), 0.0, 1.0);
        return Mix(b, a, h) - (k * h * (1 - h));
    }

    private static double SmoothMax(double a, double b, double k)
    {
        if (k <= 0)
        {
            return Math.Max(a, b);
        }

        double h = Math.Clamp(0.5 - (0.5 * (b - a) / k), 0.0, 1.0);
        return Mix(b, a, h) + (k * h * (1 - h));
    }

    private static double Mix(double a, double b, double t) => a + ((b - a) * t);

    private double Evaluate(in Prim p, double x, double y, double z)
    {
        double qx = x - p.Cx;
        double qy = y - p.Cy;
        double qz = z - p.Cz;

        switch (p.Kind)
        {
            case PrimKind.Sphere:
                return Math.Sqrt((qx * qx) + (qy * qy) + (qz * qz)) - p.P0;

            case PrimKind.Ellipsoid:
            {
                double ax = qx / p.P0;
                double ay = qy / p.P1;
                double az = qz / p.P2;
                double k0 = Math.Sqrt((ax * ax) + (ay * ay) + (az * az));
                double bx = qx / (p.P0 * p.P0);
                double by = qy / (p.P1 * p.P1);
                double bz = qz / (p.P2 * p.P2);
                double k1 = Math.Sqrt((bx * bx) + (by * by) + (bz * bz));
                return k1 < 1e-12 ? -Math.Min(p.P0, Math.Min(p.P1, p.P2)) : k0 * (k0 - 1) / k1;
            }

            case PrimKind.Capsule:
            {
                // 线段 a=(0,0,0)，b=(P0,P1,P2)，末端半径 P3；求点到线段距离再减半径
                double bx = p.P0, by = p.P1, bz = p.P2;
                double ba = (bx * bx) + (by * by) + (bz * bz);
                double t = ba <= 1e-18 ? 0 : Math.Clamp(((qx * bx) + (qy * by) + (qz * bz)) / ba, 0.0, 1.0);
                double dx = qx - (bx * t);
                double dy = qy - (by * t);
                double dz = qz - (bz * t);
                return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)) - p.P3;
            }

            case PrimKind.RoundedBox:
            {
                double ox = Math.Max(Math.Abs(qx) - p.P0, 0);
                double oy = Math.Max(Math.Abs(qy) - p.P1, 0);
                double oz = Math.Max(Math.Abs(qz) - p.P2, 0);
                double outside = Math.Sqrt((ox * ox) + (oy * oy) + (oz * oz));
                double inside = Math.Min(Math.Max(Math.Abs(qx) - p.P0, Math.Max(Math.Abs(qy) - p.P1, Math.Abs(qz) - p.P2)), 0);
                return outside + inside - p.P3;
            }

            case PrimKind.Prism:
            {
                int start = (int)p.P0;
                int count = (int)p.P1;
                double halfDepth = p.P2;
                double d2 = PolygonDistance(qx, qy, start, count);

                // 2D 距离沿 z 挤出（IQ 的 opExtrusion）：
                // 深度范围内就是 2D 距离，出了范围按「圆角矩形」方式合成，避免侧面出现折痕。
                double w0 = d2;
                double w1 = Math.Abs(qz) - halfDepth;
                double ox = Math.Max(w0, 0);
                double oy = Math.Max(w1, 0);
                return Math.Min(Math.Max(w0, w1), 0) + Math.Sqrt((ox * ox) + (oy * oy));
            }

            default:
                throw new ArgumentException($"未知基本体 {(int)p.Kind}");
        }
    }

    /// <summary>
    /// 多边形有向距离（iq 的 sdPolygon）：到各边的最近距离，配合跨越计数定内外符号。
    /// 支持凹多边形与任意顶点序，不要求凸——眼裂那种「内眼角尖、外眼角翘」的轮廓正好是凹的。
    /// </summary>
    private double PolygonDistance(double px, double py, int start, int count)
    {
        if (count < 3 || start < 0 || (start + count) * 2 > _contour.Length)
        {
            return double.PositiveInfinity;
        }

        int last = start + count - 1;
        double v0x = _contour[start * 2], v0y = _contour[(start * 2) + 1];
        double dx = px - v0x, dy = py - v0y;
        double best = (dx * dx) + (dy * dy);
        double sign = 1.0;

        for (int i = start, j = last; i <= last; j = i, i++)
        {
            double vix = _contour[i * 2], viy = _contour[(i * 2) + 1];
            double vjx = _contour[j * 2], vjy = _contour[(j * 2) + 1];

            double ex = vjx - vix, ey = vjy - viy;
            double wx = px - vix, wy = py - viy;
            double ee = (ex * ex) + (ey * ey);
            double t = ee <= 1e-18 ? 0 : Math.Clamp(((wx * ex) + (wy * ey)) / ee, 0.0, 1.0);
            double bx = wx - (ex * t), by = wy - (ey * t);
            best = Math.Min(best, (bx * bx) + (by * by));

            bool c1 = py >= viy;
            bool c2 = py < vjy;
            bool c3 = (ex * wy) > (ey * wx);
            if ((c1 && c2 && c3) || (!c1 && !c2 && !c3))
            {
                sign = -sign;
            }
        }

        return sign * Math.Sqrt(best);
    }
}
