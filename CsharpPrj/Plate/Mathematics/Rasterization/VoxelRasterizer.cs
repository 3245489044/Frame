using System;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Rasterization;

/// <summary>格写入接收器：算法只产出整数格；语义、去重、事务与落盘由调用方负责。</summary>
public interface ICellSink
{
    void Write(int x, int y, int z);
}

/// <summary>
/// 形状 → 体素格的确定性光栅化（无业务语义）：
/// 球（格心到球心距离）、XY 薄片（矩形覆盖）、折线（半格步进）。
/// <para>量化口径固定为 <c>floor(位置 / 格宽)</c>（负坐标向负无穷，不向零截断）。</para>
/// <para>不做去重、不写存储、不做边界校验：重叠格是否保留由 <see cref="ICellSink"/> 的调用方裁决。</para>
/// </summary>
public static class VoxelRasterizer
{
    /// <summary>球体光栅化；返回写出的格数。半径/格宽非正 ⇒ 0。</summary>
    public static int RasterizeSphere(
        in Vec3 centerCm, float radiusCm, float cellCm, ICellSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ValidateCell(cellCm);
        if (!(radiusCm > 0f) || float.IsNaN(radiusCm)) return 0;

        int x0 = CellOf(centerCm.X - radiusCm, cellCm);
        int x1 = CellOf(centerCm.X + radiusCm, cellCm);
        int y0 = CellOf(centerCm.Y - radiusCm, cellCm);
        int y1 = CellOf(centerCm.Y + radiusCm, cellCm);
        int z0 = CellOf(centerCm.Z - radiusCm, cellCm);
        int z1 = CellOf(centerCm.Z + radiusCm, cellCm);

        int count = 0;
        float radiusSq = radiusCm * radiusCm;
        for (int z = z0; z <= z1; z++)
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            float ox = (x + 0.5f) * cellCm - centerCm.X;
            float oy = (y + 0.5f) * cellCm - centerCm.Y;
            float oz = (z + 0.5f) * cellCm - centerCm.Z;
            if (ox * ox + oy * oy + oz * oz > radiusSq) continue;

            sink.Write(x, y, z);
            count++;
        }

        return count;
    }

    /// <summary>
    /// 轴对齐盒体光栅化（中心 + 半边长）；返回写出的格数。任一半边长/格宽非正 ⇒ 0。
    /// <para>用于有底面与高度的体（楼体/盒子）：与球/薄片共用同一格量化口径。</para>
    /// </summary>
    public static int RasterizeBox(
        in Vec3 centerCm, in Vec3 halfExtentCm, float cellCm, ICellSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ValidateCell(cellCm);
        if (!(halfExtentCm.X > 0f) || !(halfExtentCm.Y > 0f) || !(halfExtentCm.Z > 0f)
            || float.IsNaN(halfExtentCm.X) || float.IsNaN(halfExtentCm.Y) || float.IsNaN(halfExtentCm.Z))
            return 0;

        int x0 = CellOf(centerCm.X - halfExtentCm.X, cellCm);
        int x1 = CellOf(centerCm.X + halfExtentCm.X, cellCm);
        int y0 = CellOf(centerCm.Y - halfExtentCm.Y, cellCm);
        int y1 = CellOf(centerCm.Y + halfExtentCm.Y, cellCm);
        int z0 = CellOf(centerCm.Z - halfExtentCm.Z, cellCm);
        int z1 = CellOf(centerCm.Z + halfExtentCm.Z, cellCm);

        int count = 0;
        for (int z = z0; z <= z1; z++)
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            sink.Write(x, y, z);
            count++;
        }

        return count;
    }

    /// <summary>XY 平面薄片光栅化（z 固定为一层）；返回写出的格数。半宽/半高/格宽非正 ⇒ 0。</summary>
    public static int RasterizeSlab(
        float centerXCm, float centerYCm, float zCm,
        float halfWidthCm, float halfHeightCm, float cellCm, ICellSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ValidateCell(cellCm);
        if (!(halfWidthCm > 0f) || !(halfHeightCm > 0f)
            || float.IsNaN(halfWidthCm) || float.IsNaN(halfHeightCm))
            return 0;

        int x0 = CellOf(centerXCm - halfWidthCm, cellCm);
        int x1 = CellOf(centerXCm + halfWidthCm, cellCm);
        int y0 = CellOf(centerYCm - halfHeightCm, cellCm);
        int y1 = CellOf(centerYCm + halfHeightCm, cellCm);
        int zc = CellOf(zCm, cellCm);

        int count = 0;
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            sink.Write(x, y, zc);
            count++;
        }

        return count;
    }

    /// <summary>
    /// 折线光栅化（半格步进保证跨过的格都被采样；单格宽即线厚）；返回写出的格数。
    /// 零长度或格宽非正 ⇒ 0。
    /// </summary>
    public static int RasterizePolyline(
        in Vec3 fromCm, in Vec3 toCm, float cellCm, ICellSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ValidateCell(cellCm);

        var delta = toCm - fromCm;
        float length = MathF.Sqrt(Vec3.Dot(delta, delta));
        if (length < 1e-3f) return 0;

        int steps = Math.Max(1, (int)MathF.Ceiling(length / (cellCm * 0.5f)));
        int count = 0;
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            var point = fromCm + delta * t;
            sink.Write(
                CellOf(point.X, cellCm),
                CellOf(point.Y, cellCm),
                CellOf(point.Z, cellCm));
            count++;
        }

        return count;
    }

    /// <summary>任意位置（cm）→ 格坐标（Floor，负坐标不向零截断）。</summary>
    public static int CellOf(float positionCm, float cellCm)
        => (int)MathF.Floor(positionCm / cellCm);

    private static void ValidateCell(float cellCm)
    {
        if (!(cellCm > 0f) || float.IsNaN(cellCm))
            throw new ArgumentOutOfRangeException(nameof(cellCm), cellCm, "格宽必须为正");
    }
}
