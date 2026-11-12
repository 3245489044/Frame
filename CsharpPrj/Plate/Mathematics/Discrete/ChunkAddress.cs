namespace MathematicalAlgorithms.Discrete;

/// <summary>
/// 含 level 维的分块地址：20 位/轴 + 4 位 level 的整数身份，<see cref="Pack"/> 越界即抛（不回绕）。
/// <para>位布局：<c>X</c> 0..19、<c>Y</c> 20..39、<c>Z</c> 40..59、<c>Level</c> 60..63。</para>
/// <para><b>不是存档键</b>：旧 <c>ChunkSpace.ChunkKey</c> 的 long 已落盘（<c>WorldManifest.Key</c>、
/// <c>c{key:x16}.chunk</c> 文件名、区块文件内 <c>key</c> 字段、分区存档段键），改布局即破坏存档兼容；
/// 本类型只作运行期身份，跨版本持久化仍走旧键。</para>
/// </summary>
public readonly record struct ChunkAddress(int X, int Y, int Z, int Level)
{
    /// <summary>单轴位宽。</summary>
    public const int AxisBits = 20;

    /// <summary>轴偏置：把负坐标平移到无符号域。</summary>
    public const int AxisBias = 1 << (AxisBits - 1);

    /// <summary>轴下界（含）：<c>-524288</c>。</summary>
    public const int AxisMin = -AxisBias;

    /// <summary>轴上界（含）：<c>+524287</c>。<b>不对称是二补数 20 位的必然</b>（共 2^20 个编码）。</summary>
    public const int AxisMax = AxisBias - 1;

    /// <summary>level 上界（4 位）。超出 <c>GridSpec.MaxLevel</c> 的地址合法但无策略意义。</summary>
    public const int MaxLevel = 15;

    private const long AxisMask = (1L << AxisBits) - 1;
    private const int YShift = AxisBits;
    private const int ZShift = AxisBits * 2;
    private const int LevelShift = AxisBits * 3;

    /// <summary>
    /// 打包为<b>运行期</b> long（20+20+20+4 布局）；任一轴或 level 越界 ⇒ <see cref="ArgumentOutOfRangeException"/>
    /// （绝不掩码回绕）。
    /// <para><b>不是存档键</b>：持久面（`WorldManifest` / `ChunkFileFormat` / `SectionedSaveStore` /
    /// `WorldSaveCodec`）写的是旧 <c>ChunkSpace.ChunkKey</c> 的 21 位布局，两种布局不可互转。
    /// 本类型不提供隐式转换或「转持久键」便利方法；把 <see cref="Pack"/> 的结果写进任何存档面即协议破坏。</para>
    /// </summary>
    public long Pack()
    {
        EnsureAxis(X, nameof(X));
        EnsureAxis(Y, nameof(Y));
        EnsureAxis(Z, nameof(Z));
        if ((uint)Level > MaxLevel)
            throw new ArgumentOutOfRangeException(nameof(Level), Level, $"Level 必须落在 [0,{MaxLevel}]");

        return ((long)(X + AxisBias))
               | ((long)(Y + AxisBias) << YShift)
               | ((long)(Z + AxisBias) << ZShift)
               | ((long)Level << LevelShift);
    }

    /// <summary><see cref="Pack"/> 的逆；4 位 level 结构上恒落 [0,15]。</summary>
    public static ChunkAddress Unpack(long key) => new(
        (int)((key & AxisMask) - AxisBias),
        (int)(((key >> YShift) & AxisMask) - AxisBias),
        (int)(((key >> ZShift) & AxisMask) - AxisBias),
        (int)((key >> LevelShift) & 0xF));

    /// <summary>世界 cm → 该级格地址（逐轴 <c>floor(worldCm / C_level)</c>，负坐标向下取整）。</summary>
    public static ChunkAddress FromWorldCm(long xCm, long yCm, long zCm, in GridSpec spec, int level)
    {
        int cellSizeCm = spec.CellSizeCm(level);
        return new(
            ToAxis(LodPyramid.CellIndex(xCm, cellSizeCm), nameof(xCm)),
            ToAxis(LodPyramid.CellIndex(yCm, cellSizeCm), nameof(yCm)),
            ToAxis(LodPyramid.CellIndex(zCm, cellSizeCm), nameof(zCm)),
            level);
    }

    /// <summary>
    /// 同一世界体元在目标级的 <b>floor 代表格</b>。
    /// <para>级号越大格越粗（<c>C_k = C0·2^k</c>）：换到更粗级做算术右移（负坐标同样向下取整），
    /// 换到更细级做左移。恒等式：<c>Parent() == AtLevel(Level + 1)</c>。</para>
    /// </summary>
    public ChunkAddress AtLevel(int level)
    {
        if ((uint)level > MaxLevel)
            throw new ArgumentOutOfRangeException(nameof(level), level, $"level 必须落在 [0,{MaxLevel}]");
        if (level == Level)
            return this;

        int shift = Level - level;
        return new ChunkAddress(
            ShiftAxis(X, shift, nameof(X)),
            ShiftAxis(Y, shift, nameof(Y)),
            ShiftAxis(Z, shift, nameof(Z)),
            level);
    }

    /// <summary>父格（更粗一级）；已是最粗级 ⇒ 无父，抛。</summary>
    public ChunkAddress Parent()
    {
        if (Level >= MaxLevel)
            throw new InvalidOperationException($"Level={Level} 已是可表示的最粗级，没有父格");
        return AtLevel(Level + 1);
    }

    /// <summary>
    /// 本格是否覆盖 <paramref name="cell"/>（本格更粗或同级，且候选格折到本级的代表格等于本格）。
    /// <para>这是 S1「同一世界点只被一个级覆盖」的二元判据；不再另立第二套覆盖判断。</para>
    /// </summary>
    public bool Contains(in ChunkAddress cell)
    {
        if (cell.Level > Level)
            return false;
        var folded = cell.AtLevel(Level);
        return folded.X == X && folded.Y == Y && folded.Z == Z;
    }

    /// <summary>
    /// 8 个子格（<c>o ∈ {0,1}³</c>，序为 <c>ox→oy→oz</c> 字典序）；容量不足或任一子格越界 ⇒
    /// <see langword="false"/> + <paramref name="written"/>=0（不写半截、不截断）。
    /// </summary>
    public bool TryChildren(Span<ChunkAddress> destination, out int written)
    {
        written = 0;
        if (Level == 0)
            return false;
        if (destination.Length < LodPyramid.ChildrenPerParent)
            return false;

        // 先整体验界再写：越界时调用方看到的 written 恒为 0，不会拿到半套子格。
        long maxX = (long)X * 2 + 1, maxY = (long)Y * 2 + 1, maxZ = (long)Z * 2 + 1;
        long minX = (long)X * 2, minY = (long)Y * 2, minZ = (long)Z * 2;
        if (minX < AxisMin || maxX > AxisMax
            || minY < AxisMin || maxY > AxisMax
            || minZ < AxisMin || maxZ > AxisMax)
            return false;

        int childLevel = Level - 1;
        int n = 0;
        for (int ox = 0; ox < 2; ox++)
        for (int oy = 0; oy < 2; oy++)
        for (int oz = 0; oz < 2; oz++)
            destination[n++] = new ChunkAddress((int)minX + ox, (int)minY + oy, (int)minZ + oz, childLevel);

        written = n;
        return true;
    }

    /// <summary>轴坐标是否落在可打包域。</summary>
    public static bool IsAxisInRange(int value) => value >= AxisMin && value <= AxisMax;

    private static void EnsureAxis(int value, string axis)
    {
        if (!IsAxisInRange(value))
            throw new ArgumentOutOfRangeException(axis, value, $"轴坐标必须落在 [{AxisMin},{AxisMax}]");
    }

    private static int ToAxis(long value, string axis)
    {
        if (value < AxisMin || value > AxisMax)
            throw new ArgumentOutOfRangeException(axis, value, $"轴坐标必须落在 [{AxisMin},{AxisMax}]");
        return (int)value;
    }

    private static int ShiftAxis(int value, int shift, string axis)
    {
        long scaled = shift > 0 ? (long)value << shift : (long)value >> -shift;
        if (scaled < AxisMin || scaled > AxisMax)
            throw new ArgumentOutOfRangeException(axis, scaled, $"换级后轴坐标越界（必须落在 [{AxisMin},{AxisMax}]）");
        return (int)scaled;
    }
}
