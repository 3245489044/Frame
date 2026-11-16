using System;
using System.Collections.Generic;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Geometry;

/// <summary>径向叶（端口/凸起）：沿 <paramref name="Axis"/> 伸出 <paramref name="TipLength"/>，截面半径 <paramref name="Radius"/>。</summary>
public readonly record struct RadialLobe(Vec3 Axis, float TipLength, float Radius);

/// <summary>基础轮廓的径向函数：方向为单位向量，返回该方向上的半径。</summary>
public delegate float RadialBase(Vec3 direction);

/// <summary>
/// 星形曲面采样：把"基础轮廓 ∪ 若干径向叶"融成单一曲面（核心 + 端口融合的通用实现）。
/// <para>叶的径向支撑取 <c>tip * cosθ + radius</c>（胶囊支撑的径向近似），因此端口与核心之间是平滑过渡，
/// 而不是两个独立几何体拼接。</para>
/// <para>法线用球面方向的有限差分叉积求得；调用方只提供"基础半径"与叶的参数，不涉及任何业务语义。</para>
/// </summary>
public static class StarSurface
{
    private const float Epsilon = 0.02f;

    public static void Add(
        MeshBuffer mesh,
        in Vec3 center,
        RadialBase baseRadius,
        IReadOnlyList<RadialLobe> lobes,
        int segments,
        int rings,
        in MeshColor color)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(baseRadius);
        ArgumentNullException.ThrowIfNull(lobes);

        int columns = Math.Max(8, segments);
        int rows = Math.Max(6, rings);
        uint baseIndex = (uint)mesh.Vertices.Count;

        for (int ring = 0; ring <= rows; ring++)
        {
            float theta = MathF.PI * ring / rows;
            for (int column = 0; column <= columns; column++)
            {
                float phi = MathF.PI * 2f * column / columns;
                var direction = Direction(theta, phi);

                var position = center + direction * RadiusAt(direction, baseRadius, lobes);

                // 有限差分法线：θ/φ 两个切向的叉积，避免复杂轮廓的解析推导。
                var thetaDirection = Direction(theta + Epsilon, phi);
                var phiDirection = Direction(theta, phi + Epsilon);
                var thetaPoint = center + thetaDirection * RadiusAt(thetaDirection, baseRadius, lobes);
                var phiPoint = center + phiDirection * RadiusAt(phiDirection, baseRadius, lobes);

                var normal = Vec3.Cross(thetaPoint - position, phiPoint - position).Normalized();
                if (normal == Vec3.Zero) normal = direction;

                mesh.Vertices.Add(new MeshVertex(position.X, position.Y, position.Z,
                    normal.X, normal.Y, normal.Z,
                    color.R, color.G, color.B, color.A));
            }
        }

        int stride = columns + 1;
        for (int ring = 0; ring < rows; ring++)
        {
            for (int column = 0; column < columns; column++)
            {
                uint a = baseIndex + (uint)(ring * stride + column);
                uint b = a + 1;
                uint c = a + (uint)stride;
                uint d = c + 1;

                mesh.Indices.Add(a);
                mesh.Indices.Add(c);
                mesh.Indices.Add(b);
                mesh.Indices.Add(b);
                mesh.Indices.Add(c);
                mesh.Indices.Add(d);
            }
        }
    }

    /// <summary>某方向上的融合半径（基础半径 ∪ 所有叶的径向支撑），带安全钳制防止单叶炸开。</summary>
    public static float RadiusAt(in Vec3 direction, RadialBase baseRadius, IReadOnlyList<RadialLobe> lobes)
    {
        float baseValue = MathF.Max(0.01f, baseRadius(direction));
        float result = baseValue;

        for (int i = 0; i < lobes.Count; i++)
        {
            var lobe = lobes[i];
            float cos = Vec3.Dot(direction, lobe.Axis);
            if (cos <= 0f) continue;

            float reach = MathF.Max(0f, lobe.TipLength) * cos + MathF.Max(0f, lobe.Radius);
            if (reach > result) result = reach;
        }

        return MathF.Min(result, baseValue * 3.2f);
    }

    private static Vec3 Direction(float theta, float phi)
        => new(MathF.Sin(theta) * MathF.Cos(phi), MathF.Cos(theta), MathF.Sin(theta) * MathF.Sin(phi));
}
