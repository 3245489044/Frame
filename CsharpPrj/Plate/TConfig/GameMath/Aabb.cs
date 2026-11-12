namespace TConfig.GameMath;

/// <summary>
/// 共享轴对齐包围盒基元。原定义位于 GameEditor.VirtualMatrix/Math/Geometry.cs，
/// 归位到 TConfig 基元层，消除跨层业务类型依赖。
/// </summary>
public readonly struct Aabb
{
    public readonly int MinX, MinY, MinZ;
    public readonly int MaxX, MaxY, MaxZ;

    public Aabb(int minX, int minY, int minZ, int maxX, int maxY, int maxZ)
    {
        MinX = minX; MinY = minY; MinZ = minZ;
        MaxX = maxX; MaxY = maxY; MaxZ = maxZ;
    }

    public bool Contains(int x, int y, int z) =>
        x >= MinX && x <= MaxX && y >= MinY && y <= MaxY && z >= MinZ && z <= MaxZ;

    /// <summary>几何中心（cm）。分块中心/消费侧距离计算的唯一中点口径，禁止各处重写 (Min+Max)*0.5。</summary>
    public Vec3 Center => new(
        (MinX + MaxX) * 0.5f,
        (MinY + MaxY) * 0.5f,
        (MinZ + MaxZ) * 0.5f);

    public bool Intersects(in Aabb other) =>
        MinX <= other.MaxX && MaxX >= other.MinX &&
        MinY <= other.MaxY && MaxY >= other.MinY &&
        MinZ <= other.MaxZ && MaxZ >= other.MinZ;
}
