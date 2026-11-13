using MathematicalAlgorithms.Core;
using MathematicalAlgorithms.Spatial;

namespace MathematicalAlgorithms.Noise;

/// <summary>
/// 地表分带 section（Stage 0）：唯一允许从 <see cref="WorldVoxel.None"/> 产出初始内容的节。
/// <para>判据仍是 <see cref="TerrainHeightModel.Band"/>；群系只决定 Grass/Dirt 用哪种地表材质。</para>
/// </summary>
public sealed class TerrainBandSection : IWorldSection
{
    private readonly TerrainHeightModel _model;
    private readonly SurfaceRole[] _surfaces;

    public TerrainBandSection(TerrainHeightModel model, IReadOnlyList<SurfaceRole> surfaces)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        ArgumentNullException.ThrowIfNull(surfaces);
        if (surfaces.Count != model.BiomeCount)
            throw new ArgumentException(
                $"地表规则数 {surfaces.Count} 与群系数 {model.BiomeCount} 不一致", nameof(surfaces));

        _surfaces = surfaces.ToArray();

        var hash = SignatureHash.Begin();
        hash = SignatureHash.Mix(hash, model.Signature);
        foreach (var surface in _surfaces)
        {
            hash = SignatureHash.Mix(hash, (int)surface.Surface);
            hash = SignatureHash.Mix(hash, (int)surface.SubSurface);
        }
        Signature = hash;
    }

    public string Name => "terrain-band";

    public int Stage => WorldSectionStages.Terrain;

    public long Signature { get; }

    public HeightSpan HeightSpanFor(int groundMinCm, int groundMaxCm, int seaLevelCm)
    {
        int minY = groundMinCm - _model.Constants.SoilDepthCm;
        int maxY = groundMaxCm;

        // ground <= SeaLevel 的列会在 (ground, SeaLevel] 生成水；其顶面是可见面。
        if (groundMinCm <= seaLevelCm)
            maxY = Math.Max(maxY, seaLevelCm);

        return new HeightSpan(minY, maxY);
    }

    /// <summary>
    /// 地表壳是两段，而不是一整条：
    /// <list type="number">
    ///   <item>土层壳 [groundMin-SoilDepth, groundMax]：地表顶面 + 陡坎侧壁都落在这里。</item>
    ///   <item>水面 [SeaLevel, SeaLevel]：水下列从 ground 到 SeaLevel 全是水，
    ///        水-水、水-石都不生成面，唯一可见面只有海平面那一层的顶面。</item>
    /// </list>
    /// <para>旧单区间必须把 (ground, SeaLevel] 整段并进壳里才能保证「水面顶面进候选」，
    /// 于是 7 m 深的水体贡献 44 层无面候选；分段后只剩 1 层，语义不变而候选域收紧。</para>
    /// </summary>
    public HeightSpanSet HeightSpanSetFor(
        int minX, int minZ, int maxX, int maxZ,
        int groundMinCm, int groundMaxCm, int seaLevelCm)
    {
        var set = HeightSpanSet.Of(groundMinCm - _model.Constants.SoilDepthCm, groundMaxCm);
        if (groundMinCm < seaLevelCm)
            set.Add(seaLevelCm, seaLevelCm);
        return set;
    }

    public bool Apply(in WorldSectionInput input, out WorldVoxel output)
    {
        output = input.Current;
        if (!input.Current.IsNone)
            return false;

        var band = _model.Band(input.Y, input.GroundYCm);
        switch (band)
        {
            case TerrainBand.Air:
                output = WorldVoxel.Air;
                return true;

            case TerrainBand.Water:
                output = WorldVoxel.Of(WorldMaterial.Water);
                return true;

            case TerrainBand.Sand:
                output = WorldVoxel.Of(WorldMaterial.Sand);
                return true;

            case TerrainBand.Grass:
                output = WorldVoxel.Of(_surfaces[input.Biome.Primary].Surface);
                return true;

            case TerrainBand.Dirt:
                output = WorldVoxel.Of(_surfaces[input.Biome.Primary].SubSurface);
                return true;

            default: // Stone
                output = WorldVoxel.Of(WorldMaterial.Stone);
                return true;
        }
    }
}

/// <summary>洞穴 section（Stage 10）：只把实心 <see cref="WorldMaterial.Stone"/> 刻蚀成空气。</summary>
public sealed class CaveSection : IWorldSection
{
    private readonly CaveField _caves;

    public CaveSection(CaveField caves)
    {
        _caves = caves ?? throw new ArgumentNullException(nameof(caves));
        Signature = caves.Signature;
    }

    public string Name => "caves";

    public int Stage => WorldSectionStages.Caves;

    public long Signature { get; }

    public HeightSpan HeightSpanFor(int groundMinCm, int groundMaxCm, int seaLevelCm) =>
        new(groundMinCm - _caves.MaxDepthCm, groundMaxCm - _caves.MinDepthCm);

    /// <summary>
    /// 洞穴只在「刻蚀/未刻蚀」交界处产生可见面：纯空气块没有面，纯实心岩层（未刻蚀）也没有面。
    /// 因此候选取**交界层**，而不是整段 [ground-MaxDepth, ground-MinDepth]。
    /// <para>做法：沿 footprint 中心列按 <see cref="ScanStepCm"/> 粗扫 <see cref="CaveField.IsCarved"/>，
    /// 每当状态翻转就把两个采样点之间的整段标入集合，最后整体外扩一个步长，
    /// 覆盖「真实交界落在采样点之间」以及 footprint 内地面高度差带来的偏移。
    /// 粗扫步长由噪声特征尺寸（隧道格）导出，并受契约测试约束：集合必须覆盖 1cm 精扫得到的全部交界层。</para>
    /// </summary>
    public HeightSpanSet HeightSpanSetFor(
        int minX, int minZ, int maxX, int maxZ,
        int groundMinCm, int groundMaxCm, int seaLevelCm)
    {
        int top = groundMaxCm - _caves.MinDepthCm;
        int bottom = groundMinCm - _caves.MaxDepthCm;
        if (top < bottom)
            return HeightSpanSet.Empty;

        int step = ScanStepCm;
        int x = (minX + maxX) / 2;
        int z = (minZ + maxZ) / 2;
        int ground = (groundMinCm + groundMaxCm) / 2;

        // 从内容带上方一个步长起扫到下方一个步长：两端的「带外必未刻蚀」状态作为参考基线，
        // 这样带的上下沿如果正好是交界也能被检出。
        int first = top + step;
        int last = bottom - step;

        var set = HeightSpanSet.Empty;
        int prevY = first;
        bool prevCarved = _caves.IsCarved(x, first, z, ground);
        for (int y = first - step; y >= last; y -= step)
        {
            bool carved = _caves.IsCarved(x, y, z, ground);
            if (carved != prevCarved)
                set.Add(y, prevY);
            prevY = y;
            prevCarved = carved;
        }

        return set.Expand(step);
    }

    /// <summary>
    /// 粗扫步长（cm）：取隧道格边长的 1/32，限幅 [4,64]。
    /// <para>隧道刻蚀带的世界厚度约 <c>TunnelWidth × 隧道格</c>；噪声是格点插值、沿列不会突变，
    /// 用格长的 1/32 作步长可保证比「刻蚀带厚度」细一个量级以上，同时把一列上千次采样压到数百次。</para>
    /// </summary>
    internal int ScanStepCm
    {
        get
        {
            int unitsPerMeter = _caves.MaxDepthCm / _caves.Settings.MaxDepthMeters;
            int tunnelCellCm = _caves.Settings.TunnelCellMeters * unitsPerMeter;
            return Math.Clamp(tunnelCellCm / 32, 4, 64);
        }
    }

    public bool Apply(in WorldSectionInput input, out WorldVoxel output)
    {
        output = input.Current;
        if (input.Current.Material != WorldMaterial.Stone)
            return false;

        int depth = input.GroundYCm - input.Y;
        if (depth < _caves.MinDepthCm || depth > _caves.MaxDepthCm)
            return false;

        if (!_caves.IsCarved(input.X, input.Y, input.Z, input.GroundYCm))
            return false;

        output = WorldVoxel.Air;
        return true;
    }
}

/// <summary>矿脉 section（Stage 20）：只把（未被洞穴刻蚀的）<see cref="WorldMaterial.Stone"/> 替换为矿石。</summary>
public sealed class OreSection : IWorldSection
{
    private readonly OreField _ores;

    public OreSection(OreField ores)
    {
        _ores = ores ?? throw new ArgumentNullException(nameof(ores));
        Signature = ores.Signature;
    }

    public string Name => "ores";

    public int Stage => WorldSectionStages.Ores;

    public long Signature { get; }

    public HeightSpan HeightSpanFor(int groundMinCm, int groundMaxCm, int seaLevelCm) =>
        _ores.Bands.Count == 0
            ? HeightSpan.Empty
            : new HeightSpan(groundMinCm - _ores.MaxDepthCm, groundMaxCm - _ores.MinDepthCm);

    /// <summary>
    /// 矿脉**不贡献候选段**：它只把实心 Stone 原地替换成同样不透明的矿石（面剔除只比较不透明度，
    /// 两侧都不透明 ⇒ 不生成面），自身不会产生任何可见面。
    /// <para>矿石真正可见只有一种情形——紧贴空气。深部空气只可能由洞穴刻蚀产生，
    /// 而那样的矿石必然落在 <see cref="CaveSection"/> 刻蚀交界附近的区块里，已被洞穴段覆盖。
    /// 所以再叠加矿脉区间只会把大量「石头包着矿石、没有任何面」的区块算成候选
    /// （实测每列 64.6 个 16cm 层，51×51 列合计 16.8 万层）。</para>
    /// <para>挖掘后空气进入该区域时，<c>VoxelEditStore</c> 的编辑区间会把它重新纳入候选，
    /// 因此这里收缩不会漏掉玩家可见内容。</para>
    /// </summary>
    public HeightSpanSet HeightSpanSetFor(
        int minX, int minZ, int maxX, int maxZ,
        int groundMinCm, int groundMaxCm, int seaLevelCm) =>
        HeightSpanSet.Empty;

    public bool Apply(in WorldSectionInput input, out WorldVoxel output)
    {
        output = input.Current;
        if (input.Current.Material != WorldMaterial.Stone)
            return false;

        int depth = input.GroundYCm - input.Y;
        if (depth < _ores.MinDepthCm || depth > _ores.MaxDepthCm)
            return false;

        int band = _ores.BandAt(input.X, input.Y, input.Z, input.GroundYCm);
        if (band < 0)
            return false;

        output = WorldVoxel.Ore(band);
        return true;
    }
}

/// <summary>植被 section（Stage 30）：只把地表以上的空气改写为树干/树叶（跨块按世界坐标求值）。</summary>
public sealed class VegetationSection : IWorldSection
{
    private readonly VegetationField _vegetation;
    private readonly int _maxTreeTopAboveGroundCm;

    public VegetationSection(VegetationField vegetation)
    {
        _vegetation = vegetation ?? throw new ArgumentNullException(nameof(vegetation));
        _maxTreeTopAboveGroundCm = vegetation.MaxTreeTopAboveGroundCm;
        Signature = vegetation.Signature;
    }

    public string Name => "vegetation";

    public int Stage => WorldSectionStages.Vegetation;

    public long Signature { get; }

    public HeightSpan HeightSpanFor(int groundMinCm, int groundMaxCm, int seaLevelCm) =>
        new(groundMinCm, groundMaxCm + _maxTreeTopAboveGroundCm);

    /// <summary>
    /// 单闭区间表达不了「树只长在部分列」的稀疏性：抬上界必然把地面与树冠之间的空气算成内容。
    /// 候选域一律走带 footprint 的集合重载。
    /// </summary>
    public HeightSpan HeightSpanFor(
        int minX, int minZ, int maxX, int maxZ,
        int groundMinCm, int groundMaxCm, int seaLevelCm) =>
        HeightSpan.Empty;

    /// <summary>
    /// 只在 footprint 内确实有树时才抬升上界（稀疏内容，见 <see cref="IWorldSection.HeightSpanSetFor"/> 约定）。
    /// <para>树干给出 [footprint 最低地面+1, 树干顶]；树冠按树心到 footprint 的最近水平距离折算该格的垂直半高，
    /// 因此地表与树冠之间的空气不进候选，不会抢走地表配额。</para>
    /// </summary>
    public HeightSpanSet HeightSpanSetFor(
        int minX, int minZ, int maxX, int maxZ,
        int groundMinCm, int groundMaxCm, int seaLevelCm)
    {
        var set = HeightSpanSet.Empty;
        int radius = _vegetation.MaxCanopyRadiusCm;
        int cell = _vegetation.CellSizeCm;
        int cellX0 = FloorDiv(minX - radius, cell);
        int cellX1 = FloorDiv(maxX + radius, cell);
        int cellZ0 = FloorDiv(minZ - radius, cell);
        int cellZ1 = FloorDiv(maxZ + radius, cell);
        // Apply 的写入上界是「该列地面 + MaxTreeTop」；footprint 内不会更高，据此夹掉不可能有内容的块。
        int lowLimit = groundMinCm + 1;
        int highLimit = groundMaxCm + _maxTreeTopAboveGroundCm;

        for (int cellZ = cellZ0; cellZ <= cellZ1; cellZ++)
        for (int cellX = cellX0; cellX <= cellX1; cellX++)
        {
            if (!_vegetation.TryGetTree(cellX, cellZ, out var tree))
                continue;

            int dx = AxisDistance(tree.CenterX, minX, maxX);
            int dz = AxisDistance(tree.CenterZ, minZ, maxZ);
            int distanceSq = dx * dx + dz * dz;

            // 树干逐列都从该列地面+1 起（见 VegetationField.Rasterize），下界取 footprint 最低地面即可覆盖。
            if (distanceSq <= tree.TrunkRadiusCm * tree.TrunkRadiusCm)
                set.Add(lowLimit, Math.Min(tree.TrunkTopY, highLimit));

            if (tree.CanopyRadiusCm <= 0 || distanceSq > tree.CanopyRadiusCm * tree.CanopyRadiusCm)
                continue;

            double inside = 1.0 - distanceSq / (double)(tree.CanopyRadiusCm * tree.CanopyRadiusCm);
            int half = (int)(tree.VerticalRadiusCm * Math.Sqrt(inside));
            set.Add(
                Math.Max(tree.CanopyCenterY - half, lowLimit),
                Math.Min(tree.CanopyCenterY + half, highLimit));
        }

        return set;
    }

    private static int AxisDistance(int value, int min, int max) =>
        value < min ? min - value : value > max ? value - max : 0;

    private static int FloorDiv(int value, int divisor)
    {
        int quotient = value / divisor;
        if (value % divisor != 0 && (value < 0) != (divisor < 0))
            quotient--;
        return quotient;
    }

    public bool Apply(in WorldSectionInput input, out WorldVoxel output)
    {
        output = input.Current;
        if (input.Current.Material != WorldMaterial.Air)
            return false;

        if (input.Y <= input.GroundYCm || input.Y > input.GroundYCm + _maxTreeTopAboveGroundCm)
            return false;

        return _vegetation.PartAt(input.X, input.Y, input.Z, input.GroundYCm) switch
        {
            TreePart.Trunk => Assign(out output, WorldVoxel.Of(WorldMaterial.Log)),
            TreePart.Leaves => Assign(out output, WorldVoxel.Of(WorldMaterial.Leaves)),
            _ => false,
        };
    }

    private static bool Assign(out WorldVoxel output, WorldVoxel value)
    {
        output = value;
        return true;
    }
}
