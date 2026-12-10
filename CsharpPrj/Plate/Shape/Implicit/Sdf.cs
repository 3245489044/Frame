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

    /// <summary>
    /// 放样体（P0=站表起始点索引，P1=点数（= 2×站数），P3=法向外扩量）。
    /// <para>
    /// 站表每站占**两个点**：`(y, cz)` + `(rx, rz)` —— 和 head 母线 `[t, c, rx, rz]` 同一口径，
    /// 于是「配方里写的那根母线」与「隐式场里的这张面」是**同一组控制点 + 同一套自然三次样条**，
    /// 不是「拟合出一个差不多大的椭球」。差别在接缝：眼周补片与头壳如果只形状相近，
    /// 边缘必露一条缝；用同一根母线就重合，只剩外扩量那 0.2 mm。
    /// </para>
    /// <para>
    /// 内插走 <see cref="PlateShape.Curve.NaturalCubicSpline"/>（C2）：头部的颌线一条折就是
    /// 「一节一节」，椭球/线性插值做不到曲率连续。
    /// </para>
    /// </summary>
    Loft = 5,

    /// <summary>
    /// 任意截面放样（P0=站表起始点索引，P1=站数，P2=每站环点数，P3=法向外扩量）。
    /// <para>
    /// 与 <see cref="Loft"/> 的区别只有一处，但这一处决定「脸和补片是不是同一张皮」：
    /// 每一站的截面是**一条任意闭合环**（点表），不是一个椭圆（rx/rz 两个数）。
    /// 于是超椭圆、环向谐波、逐站形状演变这些「一条椭圆表达不了」的截面，
    /// 可以由**造型侧算好点**再喂进来，隐式场只负责放样——数学只有一处真源。
    /// </para>
    /// <para>
    /// 站表布局（每个站点占 `1 + N` 个点，contour 是扁平 x,y）：
    /// <c>[y, cz]</c> 后跟 N 个 <c>[dx, dz]</c>（相对环心的偏移，逆时针闭合，不重复首点）。
    /// 站间按 y 线性插值；截面形态的曲率连续性由喂进来的站密度保证（站密 2–3 mm 时误差远低于像素）。
    /// </para>
    /// </summary>
    SectionLoft = 6,

    /// <summary>
    /// 分区着色（P0,P1,P2 = 椭球半轴，与 <see cref="Ellipsoid"/> 同一口径）。
    /// <para>
    /// **不参与折叠、不改距离**，只把落在它内部的点的材质标签强制改成本 prim 的 Label。
    /// </para>
    /// <para>
    /// 这是「毫米级分区」唯一能站得住的抽象。瞳孔、虹膜纹、指甲边、唇中缝这类分区
    /// 如果做成几何台阶（把件抬高 0.15 mm 再 union），在半身模型 0.5 mm 的格距下
    /// 必然被 surface nets 直接抹掉：格距是全局预算的产物，不可能为 20 mm 的零件改到 0.1 mm。
    /// 把「形状」交给距离场、把「归属」交给标签，两者才互不牵制 —— 分区再细也不花一个三角。
    /// </para>
    /// </summary>
    Paint = 7,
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
    /// RoundedBox: P0,P1,P2=半尺寸, P3=圆角；Prism: P0=轮廓起始索引, P1=点数, P2=半深度；
    /// Loft: P0=站表起始索引, P1=点数(=2×站数), P3=法向外扩。
    /// </summary>
    public double P0, P1, P2, P3, P4, P5;
}

/// <summary>
/// 放样体的预处理结果：三条样条（rx / rz / cz 各一条）+ y 定义域 + 外扩量。
/// 在 <see cref="SdfField"/> 构造时建一次，逐点求值只做三次多项式求值。
/// </summary>
internal sealed class LoftCurve
{
    public required double[] Ts;
    public required double[] Rx;
    public required double[] Rz;
    public required double[] Cz;
    public required double[] MRx;
    public required double[] MRz;
    public required double[] MCz;
    public double Y0;
    public double Y1;
    public double Grow;
}

/// <summary>
/// 任意截面放样体的预处理结果：每站的环点偏移与环心，外加 y 定义域与外扩量。
/// 站间线性插值（点表规模大，逐环做样条得不偿失；曲率由站密度保证）。
/// </summary>
internal sealed class SectionLoftData
{
    public required double[] Ys;
    public required double[] Cz;
    /// <summary>扁平 `[station * RingCount + j]`，相对环心的 x 偏移。</summary>
    public required double[] OffX;
    /// <summary>同上，z 偏移。</summary>
    public required double[] OffZ;
    public int RingCount;
    public double Grow;

    public double Y0 => Ys[0];

    public double Y1 => Ys[Ys.Length - 1];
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
    private readonly LoftCurve?[] _lofts;
    private readonly SectionLoftData?[] _sectionLofts;
    /// <summary>任意截面放样求值用的临时环缓冲（求值是单线程的，避免每次分配）。</summary>
    private double[] _ringX = Array.Empty<double>();
    private double[] _ringZ = Array.Empty<double>();

    /// <param name="prims">基本体列表，按顺序折叠。</param>
    /// <param name="contour">2D 轮廓点表（扁平 x,y），供 <see cref="PrimKind.Prism"/> / <see cref="PrimKind.Loft"/> 引用。</param>
    public SdfField(Prim[] prims, double[]? contour = null)
    {
        if (prims == null || prims.Length == 0)
        {
            throw new ArgumentException("隐式场至少需要一个基本体");
        }

        _prims = prims;
        _contour = contour ?? Array.Empty<double>();

        // 放样体的三次样条在构造期建一次：逐点求值只做一次三点查找 + 三次多项式，
        // 而 surface nets 在 n³ 网格上要调几百万次，放在求值里必卡。
        _lofts = new LoftCurve?[prims.Length];
        _sectionLofts = new SectionLoftData?[prims.Length];
        for (int i = 0; i < prims.Length; i++)
        {
            if (prims[i].Kind == PrimKind.Loft)
            {
                _lofts[i] = BuildLoft(in prims[i]);
            }
            else if (prims[i].Kind == PrimKind.SectionLoft)
            {
                _sectionLofts[i] = BuildSectionLoft(in prims[i]);
            }
        }
    }

    private SectionLoftData BuildSectionLoft(in Prim p)
    {
        int start = (int)p.P0;
        int stations = (int)p.P1;
        int ring = (int)p.P2;
        if (stations < 2 || ring < 3)
        {
            throw new ArgumentException("SectionLoft 至少需要 2 站、每站 3 个环点");
        }

        int perStation = 1 + ring;
        int totalPoints = stations * perStation;
        if (start < 0 || ((start + totalPoints) * 2) > _contour.Length)
        {
            throw new ArgumentException("SectionLoft 站表越界");
        }

        var ys = new double[stations];
        var cz = new double[stations];
        var offX = new double[stations * ring];
        var offZ = new double[stations * ring];
        for (int i = 0; i < stations; i++)
        {
            int basePoint = start + (i * perStation);
            ys[i] = _contour[basePoint * 2];
            cz[i] = _contour[(basePoint * 2) + 1];
            if (i > 0 && ys[i] <= ys[i - 1])
            {
                throw new ArgumentException("SectionLoft 站表必须按 y 严格递增");
            }

            for (int j = 0; j < ring; j++)
            {
                int point = basePoint + 1 + j;
                offX[(i * ring) + j] = _contour[point * 2];
                offZ[(i * ring) + j] = _contour[(point * 2) + 1];
            }
        }

        if (ring > _ringX.Length)
        {
            _ringX = new double[ring];
            _ringZ = new double[ring];
        }

        return new SectionLoftData
        {
            Ys = ys,
            Cz = cz,
            OffX = offX,
            OffZ = offZ,
            RingCount = ring,
            Grow = p.P3,
        };
    }

    private LoftCurve BuildLoft(in Prim p)
    {
        int start = (int)p.P0;
        int points = (int)p.P1;
        int stations = points / 2;
        if (stations < 2 || start < 0 || ((start + points) * 2) > _contour.Length)
        {
            throw new ArgumentException("Loft 站表越界或站数不足 2");
        }

        var ts = new double[stations];
        var rx = new double[stations];
        var rz = new double[stations];
        var cz = new double[stations];
        for (int i = 0; i < stations; i++)
        {
            int a = (start + (i * 2)) * 2;
            ts[i] = _contour[a];
            cz[i] = _contour[a + 1];
            rx[i] = _contour[a + 2];
            rz[i] = _contour[a + 3];
            if (i > 0 && ts[i] <= ts[i - 1])
            {
                throw new ArgumentException("Loft 站表必须按 y 严格递增");
            }
        }

        return new LoftCurve
        {
            Ts = ts,
            Rx = rx,
            Rz = rz,
            Cz = cz,
            MRx = PlateShape.Curve.NaturalCubicSpline.SecondDerivatives(ts, rx, ReadOnlySpan<double>.Empty),
            MRz = PlateShape.Curve.NaturalCubicSpline.SecondDerivatives(ts, rz, ReadOnlySpan<double>.Empty),
            MCz = PlateShape.Curve.NaturalCubicSpline.SecondDerivatives(ts, cz, ReadOnlySpan<double>.Empty),
            Y0 = ts[0],
            Y1 = ts[stations - 1],
            Grow = p.P3,
        };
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
        int paintLabel = 0;

        for (int i = 0; i < _prims.Length; i++)
        {
            ref readonly Prim p = ref _prims[i];
            double s = Evaluate(i, in p, x, y, z);

            // paint 只改标签：不折叠、不参与「谁离得最近」，后写的覆盖先写的。
            if (p.Kind == PrimKind.Paint)
            {
                if (s < 0) paintLabel = p.Label;
                continue;
            }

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

        label = paintLabel != 0 ? paintLabel : bestLabel;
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

    private double Evaluate(int index, in Prim p, double x, double y, double z)
    {
        double qx = x - p.Cx;
        double qy = y - p.Cy;
        double qz = z - p.Cz;

        switch (p.Kind)
        {
            case PrimKind.Sphere:
                return Math.Sqrt((qx * qx) + (qy * qy) + (qz * qz)) - p.P0;

            case PrimKind.Paint:
            {
                // P5 是**形状子类型**：0 = 椭球（P0..P2 为半轴），1 = 挤出轮廓（P0=起点，P1=点数，P2=半深）。
                // 一个 prim 只能有一个 Kind，而 paint 需要「任何形状的分区」，
                // 所以用一个参数位做子类型分发，比再开 PaintPrism / PaintBox 一串枚举干净。
                if (p.P5 > 0.5)
                {
                    int start = (int)p.P0;
                    int count = (int)p.P1;
                    double d2 = PolygonDistance(qx, qy, start, count);
                    double w0 = d2;
                    double w1 = Math.Abs(qz) - p.P2;
                    double oxp = Math.Max(w0, 0);
                    double oyp = Math.Max(w1, 0);
                    return Math.Min(Math.Max(w0, w1), 0) + Math.Sqrt((oxp * oxp) + (oyp * oyp));
                }

                goto case PrimKind.Ellipsoid;
            }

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

            case PrimKind.Loft:
            {
                LoftCurve? loft = _lofts[index];
                if (loft == null)
                {
                    return double.PositiveInfinity;
                }

                // 径向用椭圆范数（零集 = 该 y 处的椭圆截面），轴向用「到 y 定义域的间隙」，
                // 两者按圆角并合成 —— 于是端面是圆角封口，不是一刀切的平面。
                double ty = Math.Clamp(qy, loft.Y0, loft.Y1);
                double cz = PlateShape.Curve.NaturalCubicSpline.Evaluate(loft.Ts, loft.Cz, loft.MCz, ty);
                double rx = PlateShape.Curve.NaturalCubicSpline.Evaluate(loft.Ts, loft.Rx, loft.MRx, ty) + loft.Grow;
                double rz = PlateShape.Curve.NaturalCubicSpline.Evaluate(loft.Ts, loft.Rz, loft.MRz, ty) + loft.Grow;
                if (rx < 1e-6) { rx = 1e-6; }
                if (rz < 1e-6) { rz = 1e-6; }

                double ex = qx / rx;
                double ez = (qz - cz) / rz;
                double k = Math.Sqrt((ex * ex) + (ez * ez));
                // 椭圆范数 → 近似欧氏距离：零集位置不受这个缩放影响（牛顿投影会把它拉回 0），
                // 只影响窄带梯度大小与平滑并的形态；取较小半轴最保守（不会高估距离）。
                double radial = (k - 1.0) * Math.Min(rx, rz);
                // 轴向是**有符号**间隙（区间内为负），不是「间隙的大小」：
                // 一律 clamp 到 0 会让区间内 gap 恒为 0，圆角并的 inside 项恒等于 0，
                // 整个包围盒的距离被压成 0 以下、又永远取不到负值 —— 等值面就提不出来。踩过。
                double gap = Math.Max(loft.Y0 - qy, qy - loft.Y1);
                double inside = Math.Min(Math.Max(radial, gap), 0.0);
                double ox2 = Math.Max(radial, 0.0);
                double oy2 = Math.Max(gap, 0.0);
                return inside + Math.Sqrt((ox2 * ox2) + (oy2 * oy2));
            }

            case PrimKind.SectionLoft:
            {
                SectionLoftData? section = _sectionLofts[index];
                if (section == null)
                {
                    return double.PositiveInfinity;
                }

                // 轴向：与 Loft 同一套圆角并（区间内 gap 为负，端面才不是一刀切）。
                double ty = Math.Clamp(qy, section.Y0, section.Y1);
                int seg = FindStation(section.Ys, ty);
                int segB = seg + 1;
                double y0 = section.Ys[seg];
                double y1 = section.Ys[segB];
                double u = y1 > y0 ? (ty - y0) / (y1 - y0) : 0.0;

                double cz = section.Cz[seg] + ((section.Cz[segB] - section.Cz[seg]) * u);
                int ring = section.RingCount;
                double grow = section.Grow;
                int ringA = seg * ring;
                int ringB = segB * ring;
                for (int j = 0; j < ring; j++)
                {
                    double ox = section.OffX[ringA + j] + ((section.OffX[ringB + j] - section.OffX[ringA + j]) * u);
                    double oz = section.OffZ[ringA + j] + ((section.OffZ[ringB + j] - section.OffZ[ringA + j]) * u);
                    // 外扩沿环心径向：对近似圆截面是精确法向，对方截面偏差远小于外扩量本身。
                    double r = Math.Sqrt((ox * ox) + (oz * oz));
                    if (r > 1e-9)
                    {
                        double scale = (r + grow) / r;
                        ox *= scale;
                        oz *= scale;
                    }

                    _ringX[j] = ox;
                    _ringZ[j] = cz + oz;
                }

                double d2 = PolygonDistanceFrom(_ringX, _ringZ, ring, qx, qz);
                double gap = Math.Max(section.Y0 - qy, qy - section.Y1);
                double inside = Math.Min(Math.Max(d2, gap), 0.0);
                double gx = Math.Max(d2, 0.0);
                double gy = Math.Max(gap, 0.0);
                return inside + Math.Sqrt((gx * gx) + (gy * gy));
            }

            default:
                throw new ArgumentException($"未知基本体 {(int)p.Kind}");
        }
    }

    /// <summary>在严格递增的 y 站表里定位区间（二分；surface nets 逐点都要查，不能线性扫）。</summary>
    private static int FindStation(double[] ys, double y)
    {
        int low = 0;
        int high = ys.Length - 1;
        if (y <= ys[0])
        {
            return 0;
        }

        if (y >= ys[high])
        {
            return high - 1;
        }

        while (high - low > 1)
        {
            int mid = (low + high) >> 1;
            if (ys[mid] <= y)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    /// <summary>同上，但多边形来自临时缓冲（任意截面放样的插值环）。</summary>
    private static double PolygonDistanceFrom(double[] xs, double[] zs, int count, double px, double pz)
    {
        if (count < 3)
        {
            return double.PositiveInfinity;
        }

        int last = count - 1;
        double dx = px - xs[0];
        double dy = pz - zs[0];
        double best = (dx * dx) + (dy * dy);
        double sign = 1.0;

        for (int i = 0, j = last; i <= last; j = i, i++)
        {
            double vix = xs[i], viy = zs[i];
            double vjx = xs[j], vjy = zs[j];
            double ex = vjx - vix, ey = vjy - viy;
            double wx = px - vix, wy = pz - viy;
            double ee = (ex * ex) + (ey * ey);
            double t = ee <= 1e-18 ? 0 : Math.Clamp(((wx * ex) + (wy * ey)) / ee, 0.0, 1.0);
            double bx = wx - (ex * t), by = wy - (ey * t);
            best = Math.Min(best, (bx * bx) + (by * by));

            bool c1 = pz >= viy;
            bool c2 = pz < vjy;
            bool c3 = (ex * wy) > (ey * wx);
            if ((c1 && c2 && c3) || (!c1 && !c2 && !c3))
            {
                sign = -sign;
            }
        }

        return sign * Math.Sqrt(best);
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
