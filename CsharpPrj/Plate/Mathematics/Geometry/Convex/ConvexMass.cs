namespace MathematicalAlgorithms.Geometry;

/// <summary>对称惯性张量（cm²·g；对角 XX/YY/ZZ，非对角 XY/YZ/ZX）。</summary>
public readonly record struct Mat3d(double XX, double YY, double ZZ, double XY, double YZ, double ZX)
{
    public static readonly Mat3d Zero = default;

    public static Mat3d operator +(in Mat3d a, in Mat3d b) => new(
        a.XX + b.XX, a.YY + b.YY, a.ZZ + b.ZZ,
        a.XY + b.XY, a.YZ + b.YZ, a.ZX + b.ZX);

    public static Mat3d operator -(in Mat3d a, in Mat3d b) => new(
        a.XX - b.XX, a.YY - b.YY, a.ZZ - b.ZZ,
        a.XY - b.XY, a.YZ - b.YZ, a.ZX - b.ZX);

    public static Mat3d operator *(in Mat3d a, double s) => new(
        a.XX * s, a.YY * s, a.ZZ * s, a.XY * s, a.YZ * s, a.ZX * s);

    public Vec3d Transform(in Vec3d v) => new(
        XX * v.X + XY * v.Y + ZX * v.Z,
        XY * v.X + YY * v.Y + YZ * v.Z,
        ZX * v.X + YZ * v.Y + ZZ * v.Z);
}

/// <summary>质量属性：体积（cm³）、质心（cm）、惯性张量（cm²·g）、质量（g）。</summary>
public readonly record struct Mass(double Volume, Vec3d Centroid, Mat3d Inertia, double MassGrams);

/// <summary>
/// 凸体解析质量属性：顶点-面分解为四面体后按有符号体积累加。
/// <para>体积/质心/惯性一次遍历得到；砖与碎片共用同一公式，因此「洞少了多少体积」必然等于「地上多了多少体积」。</para>
/// </summary>
public static class ConvexMass
{
    private const double FaceEpsilon = 1e-6;

    public static double VolumeOf(Convex convex) => Accumulate(convex, density: 1, wantInertia: false).Volume;

    public static Vec3d CentroidOf(Convex convex) => Accumulate(convex, 1, false).Centroid;

    public static Mass Compute(Convex convex, double density)
    {
        if (!(density >= 0) || double.IsNaN(density))
            throw new ArgumentOutOfRangeException(nameof(density), density, "密度必须为非负数");

        return Accumulate(convex, density, true);
    }

    private static Mass Accumulate(Convex convex, double density, bool wantInertia)
    {
        var planes = convex.Planes;
        var vertices = convex.Vertices;
        if (vertices.Length < 4) return new Mass(0, Vec3d.Zero, Mat3d.Zero, 0);

        double volume6 = 0;
        var centroidAcc = Vec3d.Zero;
        double cxx = 0, cyy = 0, czz = 0, cxy = 0, cyz = 0, czx = 0;

        var face = new List<Vec3d>(8);

        for (int p = 0; p < planes.Length; p++)
        {
            var plane = planes[p];
            face.Clear();
            for (int v = 0; v < vertices.Length; v++)
            {
                if (Math.Abs(plane.Distance(vertices[v])) <= FaceEpsilon) face.Add(vertices[v]);
            }

            if (face.Count < 3) continue;

            OrderFace(face, plane.Normal);
            var origin = face[0];
            for (int i = 1; i + 1 < face.Count; i++)
                AccumulateTriangle(origin, face[i], face[i + 1], plane.Normal,
                    ref volume6, ref centroidAcc,
                    ref cxx, ref cyy, ref czz, ref cxy, ref cyz, ref czx, wantInertia);
        }

        if (volume6 <= 0) return new Mass(0, Vec3d.Zero, Mat3d.Zero, 0);

        double volume = volume6 / 6;
        var centroid = centroidAcc / (4 * volume6);
        double grams = volume * density;

        if (!wantInertia) return new Mass(volume, centroid, Mat3d.Zero, grams);

        double trace = cxx + cyy + czz;
        var inertia = new Mat3d(
            density * (trace - cxx),
            density * (trace - cyy),
            density * (trace - czz),
            density * -cxy,
            density * -cyz,
            density * -czx);

        // 平行轴：从原点移到质心。
        double cx = centroid.X, cy = centroid.Y, cz = centroid.Z;
        var shift = new Mat3d(
            grams * (cy * cy + cz * cz),
            grams * (cx * cx + cz * cz),
            grams * (cx * cx + cy * cy),
            grams * -cx * cy,
            grams * -cy * cz,
            grams * -cz * cx);

        return new Mass(volume, centroid, inertia - shift, grams);
    }

    private static void AccumulateTriangle(
        in Vec3d a, in Vec3d b, in Vec3d c, in Vec3d outward,
        ref double volume6, ref Vec3d centroidAcc,
        ref double cxx, ref double cyy, ref double czz,
        ref double cxy, ref double cyz, ref double czx,
        bool wantInertia)
    {
        var cross = (b - a).Cross(c - a);
        if (cross.Dot(outward) < 0)
        {
            AccumulateTriangle(a, c, b, outward,
                ref volume6, ref centroidAcc, ref cxx, ref cyy, ref czz, ref cxy, ref cyz, ref czx, wantInertia);
            return;
        }

        double det = a.Dot(b.Cross(c));
        if (Math.Abs(det) <= 1e-12) return;

        volume6 += det;
        var sum = a + b + c;
        centroidAcc += sum * det;

        if (!wantInertia) return;

        double scale = det / 120.0;
        cxx += scale * (a.X * a.X + b.X * b.X + c.X * c.X + sum.X * sum.X);
        cyy += scale * (a.Y * a.Y + b.Y * b.Y + c.Y * c.Y + sum.Y * sum.Y);
        czz += scale * (a.Z * a.Z + b.Z * b.Z + c.Z * c.Z + sum.Z * sum.Z);
        cxy += scale * (a.X * a.Y + b.X * b.Y + c.X * c.Y + sum.X * sum.Y);
        cyz += scale * (a.Y * a.Z + b.Y * b.Z + c.Y * c.Z + sum.Y * sum.Z);
        czx += scale * (a.Z * a.X + b.Z * b.X + c.Z * c.X + sum.Z * sum.X);
    }

    /// <summary>把共面顶点按绕法线的角度排序（面多边形 → 扇形三角化）。</summary>
    private static void OrderFace(List<Vec3d> face, in Vec3d normal)
    {
        var center = Vec3d.Zero;
        for (int i = 0; i < face.Count; i++) center += face[i];
        center /= face.Count;

        var helper = Math.Abs(normal.X) < 0.9 ? new Vec3d(1, 0, 0) : new Vec3d(0, 1, 0);
        var u = helper.Cross(normal).Normalized();
        var w = normal.Cross(u);

        face.Sort((left, right) =>
        {
            var dl = left - center;
            var dr = right - center;
            double al = Math.Atan2(dl.Dot(w), dl.Dot(u));
            double ar = Math.Atan2(dr.Dot(w), dr.Dot(u));
            return al.CompareTo(ar);
        });
    }
}
