using TConfig.GameMath;

namespace MathematicalAlgorithms.Foundation;

/// <summary>帧原点的轴标签：世界 cm → 本地 cm 的标量换算必须指明轴（三轴原点不同）。</summary>
public enum WorldAxis : byte
{
    X = 0,
    Y = 1,
    Z = 2,
}

/// <summary>世界格坐标原点（long 体素，1 体素 = 1 cm）：无浮点误差的唯一绝对表示。</summary>
public readonly record struct WorldOrigin(long VoxelX, long VoxelY, long VoxelZ)
{
    public double Xcm => VoxelX;
    public double Ycm => VoxelY;
    public double Zcm => VoxelZ;

    /// <summary>按轴取原点（cm）。</summary>
    public double CmOf(WorldAxis axis) => axis switch
    {
        WorldAxis.X => Xcm,
        WorldAxis.Y => Ycm,
        WorldAxis.Z => Zcm,
        _ => throw new System.ArgumentOutOfRangeException(nameof(axis), axis, "未知轴"),
    };
}

/// <summary>
/// 世界帧：<see cref="Origin"/>（整数体素）+ 本地 <c>float</c> cm。
/// <para>「世界 cm → 本地 cm」必须<b>先 double 减原点、再降 float</b>；反序在 40 km 处会产生 512 cm 误差。</para>
/// <para>重基只改原点与视图矩阵，不重建网格/驻留缓存（前提：GPU 顶点已是块局部坐标）。</para>
/// </summary>
public readonly struct WorldFrame : IEquatable<WorldFrame>
{
    /// <summary>重基触发阈值（cm）：2^18 = 262,144，为 <see cref="FloatPrecision.MaxLocalExtentCm"/> 留一倍余量。</summary>
    public const float RebaseThresholdCm = 1 << 18;

    /// <summary>重基量化：原点必须是 <c>RebaseQuantumChunks × ChunkSizeCm</c> 的整数倍，避免小幅移动反复重基。</summary>
    public const int RebaseQuantumChunks = 4096;

    public WorldFrame(WorldOrigin origin, int chunkSizeCm)
    {
        if (chunkSizeCm <= 0)
            throw new System.ArgumentOutOfRangeException(nameof(chunkSizeCm), chunkSizeCm, "分块边长必须为正");

        RequireAligned(origin.VoxelX, chunkSizeCm, "origin.VoxelX");
        RequireAligned(origin.VoxelY, chunkSizeCm, "origin.VoxelY");
        RequireAligned(origin.VoxelZ, chunkSizeCm, "origin.VoxelZ");

        Origin = origin;
        ChunkSizeCm = chunkSizeCm;
    }

    public WorldOrigin Origin { get; }

    public int ChunkSizeCm { get; }

    public float ToLocalCm(double worldCm, WorldAxis axis) => (float)(worldCm - Origin.CmOf(axis));

    public Vec3 ToLocal(in Vec3 worldCm) => new(
        (float)((double)worldCm.X - Origin.Xcm),
        (float)((double)worldCm.Y - Origin.Ycm),
        (float)((double)worldCm.Z - Origin.Zcm));

    public float ToWorldCm(float localCm, WorldAxis axis) => (float)((double)localCm + Origin.CmOf(axis));

    public Vec3 ToWorld(in Vec3 localCm) => new(
        (float)((double)localCm.X + Origin.Xcm),
        (float)((double)localCm.Y + Origin.Ycm),
        (float)((double)localCm.Z + Origin.Zcm));

    /// <summary>相机本地坐标是否已越过重基阈值（NaN 不触发）。</summary>
    public bool NeedsRebase(in Vec3 cameraLocalCm)
        => MathF.Abs(cameraLocalCm.X) > RebaseThresholdCm
        || MathF.Abs(cameraLocalCm.Y) > RebaseThresholdCm
        || MathF.Abs(cameraLocalCm.Z) > RebaseThresholdCm;

    /// <summary>把世界 cm 量化到 <c>RebaseQuantumChunks × chunkSizeCm</c> 的整数倍（就近，远离零）。</summary>
    public static WorldOrigin SnapOrigin(double worldCmX, double worldCmY, double worldCmZ, int chunkSizeCm)
    {
        if (chunkSizeCm <= 0)
            throw new System.ArgumentOutOfRangeException(nameof(chunkSizeCm), chunkSizeCm, "分块边长必须为正");

        long quantumCm = (long)RebaseQuantumChunks * chunkSizeCm;
        return new WorldOrigin(
            SnapAxis(worldCmX, quantumCm),
            SnapAxis(worldCmY, quantumCm),
            SnapAxis(worldCmZ, quantumCm));
    }

    /// <summary>以给定世界位置为参照重新取帧原点；量化保证小范围平移不会改变原点。</summary>
    public WorldFrame Rebased(double worldCmX, double worldCmY, double worldCmZ)
        => new(SnapOrigin(worldCmX, worldCmY, worldCmZ, ChunkSizeCm), ChunkSizeCm);

    public bool Equals(WorldFrame other) => Origin == other.Origin && ChunkSizeCm == other.ChunkSizeCm;

    public override bool Equals(object? obj) => obj is WorldFrame other && Equals(other);

    public override int GetHashCode() => System.HashCode.Combine(Origin, ChunkSizeCm);

    public static bool operator ==(WorldFrame left, WorldFrame right) => left.Equals(right);

    public static bool operator !=(WorldFrame left, WorldFrame right) => !left.Equals(right);

    public override string ToString() => $"frame(origin=({Origin.VoxelX},{Origin.VoxelY},{Origin.VoxelZ}), chunk={ChunkSizeCm})";

    private static void RequireAligned(long value, int alignment, string name)
    {
        if (value % alignment != 0)
            throw new System.ArgumentOutOfRangeException(
                name, value, $"帧原点必须是分块边长的整数倍（{alignment} cm）");
    }

    private static long SnapAxis(double worldCm, long quantumCm)
    {
        if (!double.IsFinite(worldCm))
            throw new System.ArgumentOutOfRangeException(nameof(worldCm), worldCm, "世界坐标必须有限");

        double steps = System.Math.Round(worldCm / quantumCm, System.MidpointRounding.AwayFromZero);
        return (long)steps * quantumCm;
    }
}
