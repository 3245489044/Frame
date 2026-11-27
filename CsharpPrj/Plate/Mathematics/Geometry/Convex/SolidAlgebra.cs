namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 形状代数：全部组合子返回新 <see cref="Solid"/>，不修改入参。
/// <para>凸体对交/单平面差/切分封闭，因此实现只需在平面列表上做并集、追加与迭代切分。</para>
/// </summary>
public static class SolidAlgebra
{
    private const double MinCellVolume = 1e-6;

    /// <summary>与一个凸体求交（结果仍为凸胞并集；空交返回 <c>null</c>）。</summary>
    public static Solid? Intersect(Solid solid, Convex clip)
    {
        var cells = new List<Convex>(solid.Cells.Length);
        foreach (var cell in solid.Cells)
        {
            var planes = new Plane[cell.Planes.Length + clip.Planes.Length];
            cell.Planes.CopyTo(planes);
            clip.Planes.CopyTo(planes.AsSpan(cell.Planes.Length));

            var intersection = new Convex(planes);
            if (intersection.IsDegenerate || intersection.Volume <= MinCellVolume) continue;
            cells.Add(intersection);
        }

        return cells.Count == 0 ? null : Rewrap(solid, cells.ToArray());
    }

    /// <summary>单平面差：保留平面负侧（内部）的部分。</summary>
    public static Solid? Subtract(Solid solid, in Plane cut)
    {
        var cells = new List<Convex>(solid.Cells.Length);
        foreach (var cell in solid.Cells)
        {
            var piece = cell.WithPlane(cut);
            if (piece.IsDegenerate || piece.Volume <= MinCellVolume) continue;
            cells.Add(piece);
        }

        return cells.Count == 0 ? null : Rewrap(solid, cells.ToArray());
    }

    /// <summary>凸胞差集：按 <paramref name="remove"/> 的平面逐个切分，可能分裂成多块。</summary>
    public static Solid[] Subtract(Solid solid, Solid remove)
    {
        var pieces = new List<Convex>(solid.Cells);
        foreach (var cutter in remove.Cells)
        {
            // ReadOnlySpan 不能跨迭代器 yield 存活（CS4007）⇒ 每把刀先物化一次平面表再切分。
            var cutterPlanes = cutter.Planes.ToArray();
            var next = new List<Convex>(pieces.Count + cutterPlanes.Length);
            foreach (var piece in pieces)
                next.AddRange(SubtractConvex(piece, cutterPlanes));
            pieces = next;
            if (pieces.Count == 0) break;
        }

        if (pieces.Count == 0) return Array.Empty<Solid>();
        return new[] { Rewrap(solid, pieces.ToArray()) };
    }

    public static Solid Translate(Solid solid, in Vec3d delta) =>
        Rewrap(solid, TransformCells(solid.Cells, new Rigid(delta, Quat.Identity)));

    public static Solid Rotate(Solid solid, in Quat rotation, in Vec3d pivot) =>
        Rewrap(solid, TransformCells(solid.Cells, Rigid.AroundPivot(pivot, rotation)));

    /// <summary>阵列复制；<paramref name="filter"/> 可跳过或替换某个实例（null = 跳过）。</summary>
    public static Solid[] Repeat(Solid solid, in Vec3i count, in Vec3d step, Func<int, Solid, Solid?>? filter = null)
    {
        if (count.X < 1 || count.Y < 1 || count.Z < 1)
            throw new ArgumentOutOfRangeException(nameof(count), count, "阵列各轴至少 1 个");

        int total = count.X * count.Y * count.Z;
        var result = new List<Solid>(total);
        int index = 0;

        for (int z = 0; z < count.Z; z++)
        for (int y = 0; y < count.Y; y++)
        for (int x = 0; x < count.X; x++)
        {
            int i = index++;
            var offset = new Vec3d(x * step.X, y * step.Y, z * step.Z);
            var instance = Translate(solid, offset);
            var filtered = filter?.Invoke(i, instance) ?? instance;
            if (filtered is not null) result.Add(filtered);
        }

        return result.ToArray();
    }

    /// <summary>空心：原体减去沿法线向内收缩的核（墙/管的厚度由 <paramref name="thickness"/> 决定）。</summary>
    public static Solid? Shell(Solid solid, double thickness)
    {
        if (!(thickness > 0)) throw new ArgumentOutOfRangeException(nameof(thickness), thickness, "壁厚必须为正");

        var cells = new List<Convex>(solid.Cells.Length * 2);
        foreach (var cell in solid.Cells)
        {
            var core = cell.Shrunk(thickness);
            if (core.IsDegenerate || core.Volume <= MinCellVolume)
            {
                cells.Add(cell);
                continue;
            }

            cells.AddRange(SubtractConvex(cell, core.Planes.ToArray()));
        }

        return cells.Count == 0 ? null : Rewrap(solid, cells.ToArray());
    }

    /// <summary>倒角：对每个顶点追加一个斜切半空间（<paramref name="size"/> 为切角深度，cm）。</summary>
    public static Solid Chamfer(Solid solid, double size)
    {
        if (!(size > 0)) throw new ArgumentOutOfRangeException(nameof(size), size, "倒角尺寸必须为正");

        var cells = new Convex[solid.Cells.Length];
        for (int i = 0; i < solid.Cells.Length; i++)
        {
            var cell = solid.Cells[i];
            var centroid = ConvexMass.CentroidOf(cell);
            var vertices = cell.Vertices;
            var planes = new Plane[cell.Planes.Length + vertices.Length];
            cell.Planes.CopyTo(planes);

            int cursor = cell.Planes.Length;
            for (int v = 0; v < vertices.Length; v++)
            {
                var outward = (vertices[v] - centroid).Normalized();
                if (outward.LengthSquared <= 1e-18) continue;
                planes[cursor++] = new Plane(outward, outward.Dot(vertices[v]) - size);
            }

            var chamfered = new Convex(planes.AsSpan(0, cursor));
            cells[i] = chamfered.IsDegenerate || chamfered.Volume <= MinCellVolume ? cell : chamfered;
        }

        return Rewrap(solid, cells);
    }

    private static Convex[] TransformCells(Convex[] cells, in Rigid rigid)
    {
        var result = new Convex[cells.Length];
        for (int i = 0; i < cells.Length; i++) result[i] = cells[i].Transformed(rigid);
        return result;
    }

    /// <summary>A \ B（B 为凸体）：按 B 的每个平面切成「本平面之外 ∩ 之前所有平面之内」。</summary>
    private static IEnumerable<Convex> SubtractConvex(Convex source, Plane[] planes)
    {
        var remaining = source;

        for (int i = 0; i < planes.Length; i++)
        {
            var (inside, outside) = ConvexSplit.Split(remaining, planes[i]);
            if (!outside.IsDegenerate && outside.Volume > MinCellVolume) yield return outside;
            remaining = inside;
            if (remaining.IsDegenerate) yield break;
        }
    }

    private static Solid Rewrap(Solid source, Convex[] cells) =>
        new(source.Id, source.Material, source.Role, cells, source.Density, source.Strength);
}
