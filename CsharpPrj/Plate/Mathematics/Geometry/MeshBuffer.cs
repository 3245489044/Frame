using System;
using System.Collections.Generic;
using TConfig.GameMath;

namespace MathematicalAlgorithms.Geometry;

/// <summary>网格顶点色（直线 alpha；调用方决定是否预乘）。</summary>
public readonly record struct MeshColor(float R, float G, float B, float A)
{
    public static readonly MeshColor White = new(1f, 1f, 1f, 1f);

    public MeshColor WithAlpha(float alpha) => new(R, G, B, Math.Clamp(alpha, 0f, 1f));

    public MeshColor ScaleAlpha(float factor) => WithAlpha(A * factor);

    public static MeshColor Lerp(in MeshColor a, in MeshColor b, float t)
    {
        float k = Math.Clamp(t, 0f, 1f);
        return new MeshColor(
            a.R + (b.R - a.R) * k,
            a.G + (b.G - a.G) * k,
            a.B + (b.B - a.B) * k,
            a.A + (b.A - a.A) * k);
    }
}

/// <summary>
/// 通用网格顶点：世界空间位置 + 法线 + 顶点色。stride = 10 × 4B = 40B。
/// <para>布局顺序即 GPU 输入布局契约（POSITION0 / NORMAL0 / COLOR0），消费方不得重排字段。</para>
/// </summary>
public readonly record struct MeshVertex(
    float X, float Y, float Z,
    float NX, float NY, float NZ,
    float R, float G, float B, float A)
{
    /// <summary>每顶点 float 数量（构建顶点布局时会用到）。</summary>
    public const int FloatCount = 10;

    public Vec3 Position => new(X, Y, Z);

    public Vec3 Normal => new(NX, NY, NZ);

    public MeshVertex WithColor(in MeshColor color) => new(X, Y, Z, NX, NY, NZ, color.R, color.G, color.B, color.A);
}

/// <summary>
/// 三角网格累加器 + 常用图元三角化（球/二十面体/棱柱/扇区/圆柱/圆盘）。
/// <para>纯几何：不认任何业务语义（节点/端口/卡片），颜色只是顶点属性；调用方决定画什么。</para>
/// <para>所有图元双面可读（不保证统一绕序），消费方若开背面剔除需自行校验。</para>
/// </summary>
public sealed class MeshBuffer
{
    private const float Pi = MathF.PI;
    private const float TwoPi = Pi * 2f;

    public List<MeshVertex> Vertices { get; } = new();

    public List<uint> Indices { get; } = new();

    public int TriangleCount => Indices.Count / 3;

    public int VertexCount => Vertices.Count;

    public void Clear()
    {
        Vertices.Clear();
        Indices.Clear();
    }

    public void AddTriangle(in Vec3 a, in Vec3 b, in Vec3 c, in Vec3 normal, in MeshColor color)
    {
        uint start = (uint)Vertices.Count;
        Vertices.Add(new MeshVertex(a.X, a.Y, a.Z, normal.X, normal.Y, normal.Z,
            color.R, color.G, color.B, color.A));
        Vertices.Add(new MeshVertex(b.X, b.Y, b.Z, normal.X, normal.Y, normal.Z,
            color.R, color.G, color.B, color.A));
        Vertices.Add(new MeshVertex(c.X, c.Y, c.Z, normal.X, normal.Y, normal.Z,
            color.R, color.G, color.B, color.A));
        Indices.Add(start);
        Indices.Add(start + 1);
        Indices.Add(start + 2);
    }

    public void AddQuad(in Vec3 a, in Vec3 b, in Vec3 c, in Vec3 d, in Vec3 normal, in MeshColor color)
    {
        AddTriangle(a, b, c, normal, color);
        AddTriangle(a, c, d, normal, color);
    }

    /// <summary>轴对齐单位立方体 [-0.5, 0.5]³：体素格实例化的基础网格（缩放 = 格宽）。</summary>
    public void AddUnitCube(in MeshColor color)
    {
        const float h = 0.5f;

        AddQuad(new Vec3(-h, -h, -h), new Vec3(-h, h, -h), new Vec3(h, h, -h), new Vec3(h, -h, -h),
            new Vec3(0f, 0f, -1f), color);
        AddQuad(new Vec3(-h, -h, h), new Vec3(h, -h, h), new Vec3(h, h, h), new Vec3(-h, h, h),
            new Vec3(0f, 0f, 1f), color);
        AddQuad(new Vec3(-h, -h, -h), new Vec3(h, -h, -h), new Vec3(h, -h, h), new Vec3(-h, -h, h),
            new Vec3(0f, -1f, 0f), color);
        AddQuad(new Vec3(-h, h, -h), new Vec3(-h, h, h), new Vec3(h, h, h), new Vec3(h, h, -h),
            new Vec3(0f, 1f, 0f), color);
        AddQuad(new Vec3(-h, -h, -h), new Vec3(-h, -h, h), new Vec3(-h, h, h), new Vec3(-h, h, -h),
            new Vec3(-1f, 0f, 0f), color);
        AddQuad(new Vec3(h, -h, -h), new Vec3(h, h, -h), new Vec3(h, h, h), new Vec3(h, -h, h),
            new Vec3(1f, 0f, 0f), color);
    }

    public void AddDisc(in Vec3 center, in Vec3 normal, float radius, in MeshColor color, int sides)
    {
        Vec3 unitNormal = normal.Normalized();
        if (unitNormal == Vec3.Zero) unitNormal = new Vec3(0f, 0f, 1f);
        BuildBasis(unitNormal, out var axisX, out var axisY);
        int count = Math.Max(3, sides);

        for (int i = 0; i < count; i++)
        {
            float a0 = TwoPi * i / count;
            float a1 = TwoPi * (i + 1) / count;
            Vec3 p0 = center + axisX * (MathF.Cos(a0) * radius) + axisY * (MathF.Sin(a0) * radius);
            Vec3 p1 = center + axisX * (MathF.Cos(a1) * radius) + axisY * (MathF.Sin(a1) * radius);
            AddTriangle(center, p0, p1, unitNormal, color);
        }
    }

    public void AddCylinder(in Vec3 from, in Vec3 to, float radius, int sides, in MeshColor color)
    {
        var axis = to - from;
        float length = MathF.Sqrt(Vec3.Dot(axis, axis));
        if (length < 1e-3f) return;

        Vec3 unitAxis = axis / length;
        BuildBasis(unitAxis, out var axisX, out var axisY);
        int count = Math.Max(3, sides);

        for (int i = 0; i < count; i++)
        {
            float a0 = TwoPi * i / count;
            float a1 = TwoPi * (i + 1) / count;

            Vec3 d0 = axisX * MathF.Cos(a0) + axisY * MathF.Sin(a0);
            Vec3 d1 = axisX * MathF.Cos(a1) + axisY * MathF.Sin(a1);

            Vec3 p0 = from + d0 * radius;
            Vec3 p1 = from + d1 * radius;
            Vec3 p2 = to + d1 * radius;
            Vec3 p3 = to + d0 * radius;

            AddQuad(p0, p1, p2, p3, (d0 + d1).Normalized(), color);
        }

        AddDisc(from, -unitAxis, radius, color, count);
        AddDisc(to, unitAxis, radius, color, count);
    }

    /// <summary>以 Z 为轴的棱柱（高度沿 Z，与分层图的面片一致）。</summary>
    public void AddPrism(in Vec3 center, float radius, float height, int sides, in MeshColor color)
    {
        float half = height * 0.5f;
        var top = center + new Vec3(0f, 0f, half);
        var bottom = center - new Vec3(0f, 0f, half);
        int count = Math.Max(3, sides);

        for (int i = 0; i < count; i++)
        {
            float a0 = TwoPi * i / count;
            float a1 = TwoPi * (i + 1) / count;

            Vec3 d0 = new(MathF.Cos(a0), MathF.Sin(a0), 0f);
            Vec3 d1 = new(MathF.Cos(a1), MathF.Sin(a1), 0f);

            Vec3 p0 = bottom + d0 * radius;
            Vec3 p1 = bottom + d1 * radius;
            Vec3 p2 = top + d1 * radius;
            Vec3 p3 = top + d0 * radius;

            AddQuad(p0, p1, p2, p3, (d0 + d1).Normalized(), color);
            AddTriangle(top, p3, p2, new Vec3(0f, 0f, 1f), color);
            AddTriangle(bottom, p0, p1, new Vec3(0f, 0f, -1f), color);
        }
    }

    /// <summary>扇区（扇形棱柱）：在 XY 平面按 <paramref name="sweepRadians"/> 张开，厚度沿 Z。</summary>
    public void AddSector(in Vec3 center, float radius, float thickness, float sweepRadians,
        in MeshColor color, int sides)
    {
        float sweep = Math.Clamp(sweepRadians, 0.05f, TwoPi);
        float half = thickness * 0.5f;
        var top = center + new Vec3(0f, 0f, half);
        var bottom = center - new Vec3(0f, 0f, half);
        int steps = Math.Max(2, sides);

        for (int i = 0; i < steps; i++)
        {
            float a0 = -sweep * 0.5f + sweep * i / steps;
            float a1 = -sweep * 0.5f + sweep * (i + 1) / steps;

            Vec3 d0 = new(MathF.Cos(a0), MathF.Sin(a0), 0f);
            Vec3 d1 = new(MathF.Cos(a1), MathF.Sin(a1), 0f);

            Vec3 b0 = bottom + d0 * radius;
            Vec3 b1 = bottom + d1 * radius;
            Vec3 t0 = top + d0 * radius;
            Vec3 t1 = top + d1 * radius;

            AddTriangle(top, t0, t1, new Vec3(0f, 0f, 1f), color);
            AddTriangle(bottom, b1, b0, new Vec3(0f, 0f, -1f), color);
            AddQuad(b0, b1, t1, t0, (d0 + d1).Normalized(), color);
        }

        var endDirection = new Vec3(MathF.Cos(-sweep * 0.5f), MathF.Sin(-sweep * 0.5f), 0f);
        AddQuad(bottom, bottom + endDirection * radius, top + endDirection * radius, top, endDirection, color);
    }

    /// <summary>UV 球（Y 轴极），平滑法线；segments 为经线数，rings 为纬线数。</summary>
    public void AddSphere(in Vec3 center, float radius, in MeshColor color, int segments, int rings)
    {
        int columns = Math.Max(4, segments);
        int rows = Math.Max(3, rings);
        uint baseIndex = (uint)Vertices.Count;

        for (int ring = 0; ring <= rows; ring++)
        {
            float theta = Pi * ring / rows;
            float sinTheta = MathF.Sin(theta);
            float cosTheta = MathF.Cos(theta);

            for (int column = 0; column <= columns; column++)
            {
                float phi = TwoPi * column / columns;
                var normal = new Vec3(sinTheta * MathF.Cos(phi), cosTheta, sinTheta * MathF.Sin(phi));
                var position = center + normal * radius;
                Vertices.Add(new MeshVertex(position.X, position.Y, position.Z,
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

                Indices.Add(a);
                Indices.Add(c);
                Indices.Add(b);
                Indices.Add(b);
                Indices.Add(c);
                Indices.Add(d);
            }
        }
    }

    /// <summary>正二十面体（平面法线：每面独立三角，保持硬边）。</summary>
    public void AddIcosahedron(in Vec3 center, float radius, in MeshColor color)
    {
        float t = (1f + MathF.Sqrt(5f)) * 0.5f;

        ReadOnlySpan<Vec3> unit =
        [
            new(-1f, t, 0f), new(1f, t, 0f), new(-1f, -t, 0f), new(1f, -t, 0f),
            new(0f, -1f, t), new(0f, 1f, t), new(0f, -1f, -t), new(0f, 1f, -t),
            new(t, 0f, -1f), new(t, 0f, 1f), new(-t, 0f, -1f), new(-t, 0f, 1f),
        ];

        int[] faces =
        [
            0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11,
            1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
            3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9,
            4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
        ];

        var points = new Vec3[12];
        for (int i = 0; i < 12; i++)
        {
            var direction = unit[i].Normalized();
            points[i] = center + (direction == Vec3.Zero ? new Vec3(0f, 1f, 0f) : direction) * radius;
        }

        for (int i = 0; i < faces.Length; i += 3)
        {
            Vec3 a = points[faces[i]];
            Vec3 b = points[faces[i + 1]];
            Vec3 c = points[faces[i + 2]];
            var normal = Vec3.Cross(b - a, c - a).Normalized();
            if (normal == Vec3.Zero) normal = new Vec3(0f, 1f, 0f);
            AddTriangle(a, b, c, normal, color);
        }
    }

    /// <summary>构造与给定轴正交的平面基（用于圆盘/圆柱截面）。</summary>
    public static void BuildBasis(in Vec3 axis, out Vec3 axisX, out Vec3 axisY)
    {
        Vec3 unitAxis = axis.Normalized();
        if (unitAxis == Vec3.Zero) unitAxis = new Vec3(0f, 0f, 1f);

        Vec3 reference = MathF.Abs(unitAxis.Z) < 0.9f ? new Vec3(0f, 0f, 1f) : new Vec3(1f, 0f, 0f);
        axisX = Vec3.Cross(reference, unitAxis).Normalized();
        if (axisX == Vec3.Zero) axisX = new Vec3(1f, 0f, 0f);
        axisY = Vec3.Cross(unitAxis, axisX).Normalized();
        if (axisY == Vec3.Zero) axisY = new Vec3(0f, 1f, 0f);
    }
}
