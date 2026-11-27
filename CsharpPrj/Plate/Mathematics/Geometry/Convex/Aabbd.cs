namespace MathematicalAlgorithms.Geometry;

/// <summary>双精度轴对齐包围盒（cm）。空盒以 Min &gt; Max 表示。</summary>
public readonly record struct Aabbd(Vec3d Min, Vec3d Max)
{
    public static readonly Aabbd Empty = new(
        new Vec3d(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity),
        new Vec3d(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity));

    public bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y || Min.Z > Max.Z;

    public Vec3d Center => IsEmpty ? Vec3d.Zero : (Min + Max) * 0.5;

    public Vec3d Size => IsEmpty ? Vec3d.Zero : Max - Min;

    public double Volume => IsEmpty ? 0 : Size.X * Size.Y * Size.Z;

    public static Aabbd FromCenterSize(in Vec3d center, in Vec3d size) =>
        new(center - size * 0.5, center + size * 0.5);

    public bool Contains(in Vec3d p) =>
        !IsEmpty && p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;

    public bool Intersects(in Aabbd other) =>
        !IsEmpty && !other.IsEmpty &&
        Min.X <= other.Max.X && Max.X >= other.Min.X &&
        Min.Y <= other.Max.Y && Max.Y >= other.Min.Y &&
        Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;

    public Aabbd Union(in Aabbd other) =>
        IsEmpty ? other : other.IsEmpty ? this : new Aabbd(Vec3d.Min(Min, other.Min), Vec3d.Max(Max, other.Max));

    public Aabbd Expand(double amount) =>
        IsEmpty ? this : new Aabbd(
            new Vec3d(Min.X - amount, Min.Y - amount, Min.Z - amount),
            new Vec3d(Max.X + amount, Max.Y + amount, Max.Z + amount));

    /// <summary>盒的 8 个角（顺序固定：先 X，再 Y，后 Z 的位序）。</summary>
    public void Corners(Span<Vec3d> destination)
    {
        if (destination.Length < 8) throw new ArgumentException("至少需要 8 个槽位", nameof(destination));
        destination[0] = new Vec3d(Min.X, Min.Y, Min.Z);
        destination[1] = new Vec3d(Max.X, Min.Y, Min.Z);
        destination[2] = new Vec3d(Min.X, Max.Y, Min.Z);
        destination[3] = new Vec3d(Max.X, Max.Y, Min.Z);
        destination[4] = new Vec3d(Min.X, Min.Y, Max.Z);
        destination[5] = new Vec3d(Max.X, Min.Y, Max.Z);
        destination[6] = new Vec3d(Min.X, Max.Y, Max.Z);
        destination[7] = new Vec3d(Max.X, Max.Y, Max.Z);
    }

    /// <summary>盒的 6 个向外半空间（顺序：−X,+X,−Y,+Y,−Z,+Z）。</summary>
    public void ToPlanes(Span<Plane> destination)
    {
        if (destination.Length < 6) throw new ArgumentException("至少需要 6 个槽位", nameof(destination));
        destination[0] = new Plane(new Vec3d(-1, 0, 0), -Min.X);
        destination[1] = new Plane(new Vec3d(1, 0, 0), Max.X);
        destination[2] = new Plane(new Vec3d(0, -1, 0), -Min.Y);
        destination[3] = new Plane(new Vec3d(0, 1, 0), Max.Y);
        destination[4] = new Plane(new Vec3d(0, 0, -1), -Min.Z);
        destination[5] = new Plane(new Vec3d(0, 0, 1), Max.Z);
    }
}
