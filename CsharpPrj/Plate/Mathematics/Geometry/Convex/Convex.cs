namespace MathematicalAlgorithms.Geometry;

/// <summary>刚体变换（平移 cm + 四元数旋转，绕原点）。</summary>
public readonly record struct Rigid(Vec3d Translation, Quat Rotation)
{
    public static Rigid Identity => new(Vec3d.Zero, Quat.Identity);

    public Vec3d Apply(in Vec3d point)
    {
        var (x, y, z) = Rotation.Rotate(point.X, point.Y, point.Z);
        return new Vec3d(x, y, z) + Translation;
    }

    /// <summary>绕 <paramref name="pivot"/> 旋转后再平移。</summary>
    public static Rigid AroundPivot(in Vec3d pivot, in Quat rotation, in Vec3d translation = default)
    {
        var rotatedPivot = rotation.Rotate(pivot.X, pivot.Y, pivot.Z);
        var offset = pivot - new Vec3d(rotatedPivot.X, rotatedPivot.Y, rotatedPivot.Z);
        return new Rigid(offset + translation, rotation);
    }
}

/// <summary>
/// 凸体：半空间交集（法线朝外，内部 <c>n·p - Offset ≤ 0</c>）。
/// <para>唯一的形状载体：砖/梁/柱/拱石/碎片都是凸体或其并集；不引入三角网格作为真值。</para>
/// <para>构造时一次性求出顶点与紧包围盒；顶点来自三平面求交 + 全平面约束过滤，重复点按 1e-6 cm 去重。</para>
/// </summary>
public sealed class Convex
{
    private const double PlaneEpsilon = 1e-9;
    private const double VertexEpsilon = 1e-6;

    private readonly Plane[] _planes;
    private readonly Vec3d[] _vertices;

    public Convex(ReadOnlySpan<Plane> planes)
    {
        if (planes.Length < 4)
            throw new ArgumentException($"凸体至少需要 4 个半空间，实际 {planes.Length}", nameof(planes));

        _planes = new Plane[planes.Length];
        for (int i = 0; i < planes.Length; i++)
        {
            if (!planes[i].TryNormalize(out var normalized))
                throw new ArgumentException($"第 {i} 个半空间法线为零", nameof(planes));
            _planes[i] = normalized;
        }

        _vertices = BuildVertices(_planes);
        Bounds = BuildBounds(_vertices);
    }

    public ReadOnlySpan<Plane> Planes => _planes;

    public ReadOnlySpan<Vec3d> Vertices => _vertices;

    /// <summary>顶点不足 4 个 ⇒ 体积为零的退化体；所有产物流必须显式过滤。</summary>
    public bool IsDegenerate => _vertices.Length < 4;

    public Aabbd Bounds { get; }

    public double Volume => ConvexMass.VolumeOf(this);

    public Mass ComputeMass(double density) => ConvexMass.Compute(this, density);

    public bool Contains(in Vec3d point)
    {
        for (int i = 0; i < _planes.Length; i++)
        {
            if (_planes[i].Distance(point) > VertexEpsilon) return false;
        }

        return true;
    }

    /// <summary>
    /// 射线求交（slab 法）：<paramref name="direction"/> 必须是单位向量；
    /// 返回进入距离，起点在内部返回 0，未命中返回 <see cref="double.PositiveInfinity"/>。
    /// </summary>
    public double Raycast(in Vec3d origin, in Vec3d direction)
    {
        double tEnter = double.NegativeInfinity;
        double tExit = double.PositiveInfinity;

        for (int i = 0; i < _planes.Length; i++)
        {
            var plane = _planes[i];
            double denominator = plane.Normal.Dot(direction);
            double distance = plane.Distance(origin);

            if (Math.Abs(denominator) < PlaneEpsilon)
            {
                if (distance > VertexEpsilon) return double.PositiveInfinity;
                continue;
            }

            double t = -distance / denominator;
            if (denominator < 0)
            {
                if (t > tEnter) tEnter = t;
            }
            else
            {
                if (t < tExit) tExit = t;
            }
        }

        if (tEnter > tExit) return double.PositiveInfinity;
        return tEnter > 0 ? tEnter : 0;
    }

    public Convex Transformed(in Rigid rigid)
    {
        var planes = new Plane[_planes.Length];
        for (int i = 0; i < _planes.Length; i++)
        {
            var plane = _planes[i];
            var (nx, ny, nz) = rigid.Rotation.Rotate(plane.Normal.X, plane.Normal.Y, plane.Normal.Z);
            var normal = new Vec3d(nx, ny, nz);
            planes[i] = new Plane(normal, plane.Offset + normal.Dot(rigid.Translation));
        }

        return new Convex(planes);
    }

    /// <summary>追加一个半空间（内部为 <paramref name="cut"/> 的负侧）。</summary>
    public Convex WithPlane(in Plane cut)
    {
        var planes = new Plane[_planes.Length + 1];
        _planes.CopyTo(planes, 0);
        planes[^1] = cut;
        return new Convex(planes);
    }

    /// <summary>沿各平面法线向内收缩 <paramref name="thickness"/>（盒/棱柱精确，其他为内逼近）。</summary>
    public Convex Shrunk(double thickness)
    {
        if (!(thickness > 0)) return this;

        var planes = new Plane[_planes.Length];
        for (int i = 0; i < _planes.Length; i++)
        {
            planes[i] = new Plane(_planes[i].Normal, _planes[i].Offset - thickness);
        }

        return new Convex(planes);
    }

    private static Vec3d[] BuildVertices(Plane[] planes)
    {
        var result = new List<Vec3d>(16);
        int count = planes.Length;

        for (int i = 0; i < count - 2; i++)
        {
            for (int j = i + 1; j < count - 1; j++)
            {
                for (int k = j + 1; k < count; k++)
                {
                    if (!TryIntersect(planes[i], planes[j], planes[k], out var point)) continue;
                    if (!SatisfiesAll(planes, point)) continue;
                    if (ContainsPoint(result, point)) continue;
                    result.Add(point);
                }
            }
        }

        return result.ToArray();
    }

    private static bool TryIntersect(in Plane a, in Plane b, in Plane c, out Vec3d point)
    {
        var bc = b.Normal.Cross(c.Normal);
        double determinant = a.Normal.Dot(bc);
        if (Math.Abs(determinant) < 1e-9)
        {
            point = default;
            return false;
        }

        var ca = c.Normal.Cross(a.Normal);
        var ab = a.Normal.Cross(b.Normal);
        point = (bc * a.Offset + ca * b.Offset + ab * c.Offset) / determinant;
        return point.IsFinite;
    }

    private static bool SatisfiesAll(Plane[] planes, in Vec3d point)
    {
        for (int i = 0; i < planes.Length; i++)
        {
            if (planes[i].Distance(point) > VertexEpsilon) return false;
        }

        return true;
    }

    private static bool ContainsPoint(List<Vec3d> points, in Vec3d candidate)
    {
        for (int i = 0; i < points.Count; i++)
        {
            if ((points[i] - candidate).LengthSquared <= VertexEpsilon * VertexEpsilon) return true;
        }

        return false;
    }

    private static Aabbd BuildBounds(Vec3d[] vertices)
    {
        if (vertices.Length == 0) return Aabbd.Empty;

        var min = vertices[0];
        var max = vertices[0];
        for (int i = 1; i < vertices.Length; i++)
        {
            min = Vec3d.Min(min, vertices[i]);
            max = Vec3d.Max(max, vertices[i]);
        }

        return new Aabbd(min, max);
    }
}
