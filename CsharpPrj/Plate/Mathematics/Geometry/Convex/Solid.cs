namespace MathematicalAlgorithms.Geometry;

/// <summary>结构角色：决定是否参与失稳传播与接触求解。</summary>
public enum StructuralRole
{
    Ground = 0,
    Foundation = 1,
    Column = 2,
    Beam = 3,
    Wall = 4,
    Slab = 5,
    Arch = 6,
    Decoration = 7,
}

/// <summary>
/// 形状真值单元：凸胞并集 + 材质 + 角色 + 密度 + 强度。
/// <para>砖是一个 <see cref="Solid"/>，梁/柱/拱石也是；碎片是构件被切分后的凸胞。</para>
/// <para>不可变：所有组合子返回新实例，不修改入参。</para>
/// </summary>
public sealed class Solid
{
    public Solid(
        int id,
        byte material,
        StructuralRole role,
        Convex[] cells,
        double density,
        double strength)
    {
        if (cells is null || cells.Length == 0)
            throw new ArgumentException("Solid 至少需要一个凸胞", nameof(cells));
        if (!(density >= 0) || double.IsNaN(density))
            throw new ArgumentOutOfRangeException(nameof(density), density, "密度必须为非负数");
        if (!(strength >= 0) || double.IsNaN(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "强度必须为非负数");

        Id = id;
        Material = material;
        Role = role;
        Cells = cells;
        Density = density;
        Strength = strength;
    }

    public int Id { get; }

    public byte Material { get; }

    public StructuralRole Role { get; }

    public Convex[] Cells { get; }

    /// <summary>g/cm³。</summary>
    public double Density { get; }

    /// <summary>允许压应力（kPa）。</summary>
    public double Strength { get; }

    public bool IsConvexCell => Cells.Length == 1;

    public Mass Mass => ComputeMass(Cells, Density);

    /// <summary>凸胞并集的质量属性：体积加权质心 + 各胞惯性平移到并集质心。</summary>
    public static Mass ComputeMass(ReadOnlySpan<Convex> cells, double density)
    {
        double volume = 0;
        var centroidAcc = Vec3d.Zero;
        var parts = new Mass[cells.Length];

        for (int i = 0; i < cells.Length; i++)
        {
            var part = cells[i].ComputeMass(density);
            parts[i] = part;
            volume += part.Volume;
            centroidAcc += part.Centroid * part.Volume;
        }

        if (!(volume > 0)) return new Mass(0, Vec3d.Zero, Mat3d.Zero, 0);

        var centroid = centroidAcc / volume;
        var inertia = Mat3d.Zero;
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var delta = centroid - part.Centroid;
            var shift = new Mat3d(
                delta.Y * delta.Y + delta.Z * delta.Z,
                delta.X * delta.X + delta.Z * delta.Z,
                delta.X * delta.X + delta.Y * delta.Y,
                -delta.X * delta.Y,
                -delta.Y * delta.Z,
                -delta.Z * delta.X);

            inertia += part.Inertia + shift * part.MassGrams;
        }

        return new Mass(volume, centroid, inertia, volume * density);
    }
}
