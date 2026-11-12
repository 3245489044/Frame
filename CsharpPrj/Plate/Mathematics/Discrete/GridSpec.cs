using System.Numerics;

namespace MathematicalAlgorithms.Discrete;

/// <summary>
/// 格/级契约：体素量子、分块边长位移、LOD 级数上限的唯一声明点。
/// <para>取代散落的「chunkSize 必须 2 的幂」隐式约定：非法组合在<b>构造时</b>抛
/// （沿用 <c>ChunkSpace.ShiftOf</c> 的「不静默近似」原则）。</para>
/// <para><see langword="default"/> 是结构性非法值（字段全 0），由 <see cref="IsValid"/> 显式暴露，
/// 依赖有效性的成员抛 <see cref="InvalidOperationException"/>，不静默按 0 级解释。</para>
/// </summary>
public readonly record struct GridSpec
{
    /// <summary>分块边长位移下界：chunkSize = 1&lt;&lt;1 = 2 cm（再小则失去「分块」意义）。</summary>
    public const int MinChunkShift = 1;

    /// <summary>分块边长位移上界：chunkSize = 1&lt;&lt;12 = 4096 cm。</summary>
    public const int MaxChunkShift = 12;

    /// <summary>级数下界（只允许 LOD0）。</summary>
    public const int MinMaxLevel = 0;

    /// <summary>级数上界；与 <see cref="ChunkAddress.MaxLevel"/> 解耦（地址位宽是存储面，级数是策略面）。</summary>
    public const int MaxMaxLevel = 12;

    public GridSpec(int voxelSizeCm, int chunkShift, int maxLevel)
    {
        if (voxelSizeCm <= 0)
            throw new ArgumentOutOfRangeException(nameof(voxelSizeCm), voxelSizeCm, "VoxelSizeCm 必须 > 0");
        if (chunkShift < MinChunkShift || chunkShift > MaxChunkShift)
            throw new ArgumentOutOfRangeException(
                nameof(chunkShift), chunkShift, $"ChunkShift 必须落在 [{MinChunkShift},{MaxChunkShift}]");
        if (maxLevel < MinMaxLevel || maxLevel > MaxMaxLevel)
            throw new ArgumentOutOfRangeException(
                nameof(maxLevel), maxLevel, $"MaxLevel 必须落在 [{MinMaxLevel},{MaxMaxLevel}]");

        VoxelSizeCm = voxelSizeCm;
        ChunkShift = chunkShift;
        MaxLevel = maxLevel;
    }

    /// <summary>体素量子（cm，1 = 世界量子）。</summary>
    public int VoxelSizeCm { get; }

    /// <summary>分块边长位移：chunkSize = 1 &lt;&lt; ChunkShift。</summary>
    public int ChunkShift { get; }

    /// <summary>最高 LOD 级（0..MaxLevel）。</summary>
    public int MaxLevel { get; }

    /// <summary>字段是否落在合法域；<see langword="default"/> 恒为 <see langword="false"/>。</summary>
    public bool IsValid => VoxelSizeCm > 0
                           && ChunkShift >= MinChunkShift && ChunkShift <= MaxChunkShift
                           && MaxLevel >= MinMaxLevel && MaxLevel <= MaxMaxLevel;

    /// <summary>分块边长 C0（cm）。</summary>
    public int ChunkSizeCm
    {
        get
        {
            EnsureValid();
            return 1 << ChunkShift;
        }
    }

    /// <summary>第 <paramref name="level"/> 级的格边长 C_k = C0 · 2^k（cm）。</summary>
    public int CellSizeCm(int level)
    {
        EnsureValid();
        if (level < 0 || level > MaxLevel)
            throw new ArgumentOutOfRangeException(nameof(level), level, $"level 必须落在 [0,{MaxLevel}]");
        return ChunkSizeCm << level;
    }

    /// <summary>
    /// 格边长 → 级号（<see cref="CellSizeCm"/> 的逆）。
    /// <para>非 2 的幂、小于 C0、超过 <see cref="MaxLevel"/> ⇒ 抛（不返回近似级号）。</para>
    /// </summary>
    public int LevelOf(int cellSizeCm)
    {
        EnsureValid();
        if (cellSizeCm <= 0 || (cellSizeCm & (cellSizeCm - 1)) != 0)
            throw new ArgumentException($"cellSizeCm 必须是 2 的幂，实际 {cellSizeCm}", nameof(cellSizeCm));

        int level = BitOperations.Log2((uint)cellSizeCm) - ChunkShift;
        if (level < 0 || level > MaxLevel)
            throw new ArgumentOutOfRangeException(
                nameof(cellSizeCm), cellSizeCm, $"格边长不在 [C0={ChunkSizeCm}, C{MaxLevel}={CellSizeCm(MaxLevel)}] 内");
        return level;
    }

    private void EnsureValid()
    {
        if (!IsValid)
            throw new InvalidOperationException(
                "GridSpec 未初始化（default）或字段非法；请用 new GridSpec(voxelSizeCm, chunkShift, maxLevel) 构造");
    }
}
