namespace PlateShape.Implicit;

/// <summary>等值面提取结果：位置、法线、每顶点材质标签、三角索引。</summary>
public sealed class ImplicitMesh
{
    public double[] Positions { get; init; } = Array.Empty<double>();
    public double[] Normals { get; init; } = Array.Empty<double>();
    public int[] Labels { get; init; } = Array.Empty<int>();
    public int[] Indices { get; init; } = Array.Empty<int>();
    public int Vertices => Labels.Length;
    public int Triangles => Indices.Length / 3;
}

/// <summary>
/// Naive Surface Nets：每个跨越等值面的体素产出一个顶点（取 12 条边过零点的平均），
/// 相邻体素之间连四边形。
/// <para>
/// 为什么不用 marching cubes：MC 的 256 项查表会产出大量细碎三角、且同一网格内边长极不匀；
/// 对「低多边形 + 硬表面」的目标，surface nets 天然给出四边面、顶点数 ≈ 表面积/格距²，
/// 三角预算好估，而且不需要那张表——表是这一层最容易抄错、又最难发现的地方。
/// </para>
/// <para>
/// 代价：顶点会略微「缩」进等值面（平均过零点不等于最近点）。所以每个顶点再沿梯度做两步牛顿投影，
/// 把误差压到二阶。不做这一步，球会明显小一圈。
/// </para>
/// </summary>
public static class SurfaceNets
{
    private readonly struct Edge
    {
        public readonly int A;
        public readonly int B;

        public Edge(int a, int b)
        {
            A = a;
            B = b;
        }
    }

    // 8 个角的边：x(4) + y(4) + z(4)
    private static readonly Edge[] Edges =
    {
        new(0, 1), new(2, 3), new(4, 5), new(6, 7),
        new(0, 2), new(1, 3), new(4, 6), new(5, 7),
        new(0, 4), new(1, 5), new(2, 6), new(3, 7),
    };

    public static ImplicitMesh Build(
        SdfField field,
        double minX,
        double minY,
        double minZ,
        double maxX,
        double maxY,
        double maxZ,
        int res,
        double iso)
    {
        if (res < 4 || res > 256)
        {
            throw new ArgumentException("体素分辨率必须在 4..256");
        }

        if (maxX <= minX || maxY <= minY || maxZ <= minZ)
        {
            throw new ArgumentException("包围盒必须非退化");
        }

        int n = res + 1;
        var h = new double[3]
        {
            (maxX - minX) / res,
            (maxY - minY) / res,
            (maxZ - minZ) / res,
        };

        // ── 采样 ────────────────────────────────────────────────
        var samples = new double[n * n * n];
        for (int k = 0; k < n; k++)
        {
            double z = minZ + (k * h[2]);
            for (int j = 0; j < n; j++)
            {
                double y = minY + (j * h[1]);
                int row = (k * n * n) + (j * n);
                for (int i = 0; i < n; i++)
                {
                    samples[row + i] = field.Distance(minX + (i * h[0]), y, z) - iso;
                }
            }
        }

        // ── 顶点 ────────────────────────────────────────────────
        var cellIndex = new int[res * res * res];
        Array.Fill(cellIndex, -1);
        var positions = new List<double>();
        var labels = new List<int>();
        var corner = new double[8];
        int cellStride = res * res;

        for (int ck = 0; ck < res; ck++)
        {
            for (int cj = 0; cj < res; cj++)
            {
                for (int ci = 0; ci < res; ci++)
                {
                    int mask = 0;
                    for (int c = 0; c < 8; c++)
                    {
                        int sx = c & 1, sy = (c >> 1) & 1, sz = (c >> 2) & 1;
                        double v = samples[((ck + sz) * n + (cj + sy)) * n + (ci + sx)];
                        corner[c] = v;
                        if (v < 0)
                        {
                            mask |= 1 << c;
                        }
                    }

                    if (mask == 0 || mask == 255)
                    {
                        continue;
                    }

                    double ax = 0, ay = 0, az = 0;
                    int hits = 0;
                    for (int e = 0; e < Edges.Length; e++)
                    {
                        int a = Edges[e].A, b = Edges[e].B;
                        double va = corner[a], vb = corner[b];
                        if ((va < 0) == (vb < 0))
                        {
                            continue;
                        }

                        double t = Math.Abs(vb - va) < 1e-15 ? 0.5 : va / (va - vb);
                        double px = ci + ((a & 1) + (((b & 1) - (a & 1)) * t));
                        double py = cj + (((a >> 1) & 1) + ((((b >> 1) & 1) - ((a >> 1) & 1)) * t));
                        double pz = ck + (((a >> 2) & 1) + ((((b >> 2) & 1) - ((a >> 2) & 1)) * t));
                        ax += px;
                        ay += py;
                        az += pz;
                        hits++;
                    }

                    if (hits == 0)
                    {
                        continue;
                    }

                    double x = minX + (ax / hits) * h[0];
                    double y = minY + (ay / hits) * h[1];
                    double z = minZ + (az / hits) * h[2];

                    // 两步牛顿投影：把「平均过零点」拉回最近的等值面点。
                    // 步长要钳住一个 cell 尺度：椭球用的是 IQ 缩放近似，|∇d| 可能偏离 1，
                    // 无钳制时一次过冲就会把顶点甩到包围盒外（并连带把四边形绕序判反）。
                    double maxStep = 2.0 * Math.Min(h[0], Math.Min(h[1], h[2]));
                    for (int step = 0; step < 2; step++)
                    {
                        field.Gradient(x, y, z, Math.Min(h[0], Math.Min(h[1], h[2])) * 0.5, out double gx, out double gy, out double gz);
                        double g2 = (gx * gx) + (gy * gy) + (gz * gz);
                        if (g2 < 1e-24)
                        {
                            break;
                        }

                        double f = field.Distance(x, y, z) - iso;
                        if (Math.Abs(f) / Math.Sqrt(g2) > maxStep)
                        {
                            f = Math.Sign(f) * maxStep * Math.Sqrt(g2);
                        }

                        x -= f * gx / g2;
                        y -= f * gy / g2;
                        z -= f * gz / g2;
                    }

                    cellIndex[(ck * cellStride) + (cj * res) + ci] = positions.Count / 3;
                    positions.Add(x);
                    positions.Add(y);
                    positions.Add(z);
                    field.Distance(x, y, z, out int label);
                    labels.Add(label);
                }
            }
        }

        // ── 法线：用梯度，而不是面积加权（后者在凹角会塌）──
        // 必须排在四边形之前：四边形要靠顶点法线定向（见下）。
        var normals = new double[positions.Count];
        double eps = Math.Min(h[0], Math.Min(h[1], h[2])) * 0.5;
        for (int v = 0; v < labels.Count; v++)
        {
            double x = positions[(v * 3) + 0];
            double y = positions[(v * 3) + 1];
            double z = positions[(v * 3) + 2];
            field.Gradient(x, y, z, eps, out double gx, out double gy, out double gz);
            double len = Math.Sqrt((gx * gx) + (gy * gy) + (gz * gz));
            if (len < 1e-12)
            {
                normals[(v * 3) + 0] = 0;
                normals[(v * 3) + 1] = 1;
                normals[(v * 3) + 2] = 0;
                continue;
            }

            normals[(v * 3) + 0] = gx / len;
            normals[(v * 3) + 1] = gy / len;
            normals[(v * 3) + 2] = gz / len;
        }

        // ── 四边形 ──────────────────────────────────────────────
        // 定向依据必须是**这块面自己的外法线**（四顶点法线均值），而不是生成它的那个轴向量：
        // 球面朝 −x 的一侧，用 +x 去比会把绕序判反，症状是「恰好一半三角形反了」。
        var indices = new List<int>();

        void AddTri(int a, int b, int c, double nx, double ny, double nz)
        {
            double ax = positions[(a * 3) + 0], ay = positions[(a * 3) + 1], az = positions[(a * 3) + 2];
            double bx = positions[(b * 3) + 0], by = positions[(b * 3) + 1], bz = positions[(b * 3) + 2];
            double cx = positions[(c * 3) + 0], cy = positions[(c * 3) + 1], cz = positions[(c * 3) + 2];
            double ux = bx - ax, uy = by - ay, uz = bz - az;
            double vx = cx - ax, vy = cy - ay, vz = cz - az;
            double gx = (uy * vz) - (uz * vy);
            double gy = (uz * vx) - (ux * vz);
            double gz = (ux * vy) - (uy * vx);

            // 面积阈值：投影后的顶点会成对撞在一起（尖角、薄壁处两个 cell 落到同一点），
            // 于是四边形退化成零面积三角。零面积三角在渲染上看不见，但几何门禁会判 error，
            // 所以在这里就丢掉——这是装配层的责任，不该让下游去修。
            if (Math.Sqrt((gx * gx) + (gy * gy) + (gz * gz)) < 1e-9)
            {
                return;
            }

            if (((gx * nx) + (gy * ny) + (gz * nz)) < 0)
            {
                indices.Add(a); indices.Add(c); indices.Add(b);
                return;
            }

            indices.Add(a); indices.Add(b); indices.Add(c);
        }

        void Quad(int c0, int c1, int c2, int c3)
        {
            if (c0 < 0 || c1 < 0 || c2 < 0 || c3 < 0)
            {
                return;
            }

            double nx = normals[(c0 * 3) + 0] + normals[(c1 * 3) + 0] + normals[(c2 * 3) + 0] + normals[(c3 * 3) + 0];
            double ny = normals[(c0 * 3) + 1] + normals[(c1 * 3) + 1] + normals[(c2 * 3) + 1] + normals[(c3 * 3) + 1];
            double nz = normals[(c0 * 3) + 2] + normals[(c1 * 3) + 2] + normals[(c2 * 3) + 2] + normals[(c3 * 3) + 2];

            // 四个角可能只有三个不同（两个 cell 的顶点撞在一起），按实际点数降级成三角/丢弃，
            // 而不是硬塞两个三角再让它们各自退化。
            // 不用 stackalloc：这个函数在 res³ 的内层循环里被调用数百万次，循环内 stackalloc 会一路累积。
            int v0 = -1, v1 = -1, v2 = -1, v3 = -1, n = 0;
            for (int i = 0; i < 4; i++)
            {
                int c = i == 0 ? c0 : i == 1 ? c1 : i == 2 ? c2 : c3;
                if (c == v0 || c == v1 || c == v2 || c == v3)
                {
                    continue;
                }

                if (n == 0) { v0 = c; }
                else if (n == 1) { v1 = c; }
                else if (n == 2) { v2 = c; }
                else { v3 = c; }

                n++;
            }

            if (n < 3)
            {
                return;
            }

            if (n == 3)
            {
                AddTri(v0, v1, v2, nx, ny, nz);
                return;
            }

            AddTri(v0, v1, v2, nx, ny, nz);
            AddTri(v0, v2, v3, nx, ny, nz);
        }

        for (int k = 0; k < n; k++)
        {
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    int baseIdx = ((k * n) + j) * n + i;
                    bool in0 = samples[baseIdx] < 0;

                    if (i + 1 < n && in0 != samples[baseIdx + 1] < 0 && j > 0 && k > 0 && j < res && k < res)
                    {
                        Quad(
                            cellIndex[((k - 1) * cellStride) + ((j - 1) * res) + i],
                            cellIndex[((k - 1) * cellStride) + (j * res) + i],
                            cellIndex[(k * cellStride) + (j * res) + i],
                            cellIndex[(k * cellStride) + ((j - 1) * res) + i]);
                    }

                    if (j + 1 < n && i > 0 && k > 0 && in0 != samples[baseIdx + n] < 0 && i < res && k < res)
                    {
                        Quad(
                            cellIndex[((k - 1) * cellStride) + (j * res) + (i - 1)],
                            cellIndex[((k - 1) * cellStride) + (j * res) + i],
                            cellIndex[(k * cellStride) + (j * res) + i],
                            cellIndex[(k * cellStride) + (j * res) + (i - 1)]);
                    }

                    if (k + 1 < n && i > 0 && j > 0 && in0 != samples[baseIdx + (n * n)] < 0 && i < res && j < res)
                    {
                        Quad(
                            cellIndex[(k * cellStride) + ((j - 1) * res) + (i - 1)],
                            cellIndex[(k * cellStride) + ((j - 1) * res) + i],
                            cellIndex[(k * cellStride) + (j * res) + i],
                            cellIndex[(k * cellStride) + (j * res) + (i - 1)]);
                    }
                }
            }
        }

        return new ImplicitMesh
        {
            Positions = positions.ToArray(),
            Normals = normals,
            Labels = labels.ToArray(),
            Indices = indices.ToArray(),
        };
    }
}
