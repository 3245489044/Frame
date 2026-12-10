using PlateShape.Curve;
using PlateShape.Protocol;

namespace PlateShape.Api;

/// <summary>
/// Shape 内核的唯一入口：所有算子都是**无状态纯函数**（同样的输入字节 → 同样输出字节），
/// 便于把结果直接当缓存键，也便于在 Node 与浏览器里跑出完全一致的几何。
/// <para>
/// 纪律：这里不读取任何配置、不写文件、不持全局可变状态。管线策略（取点、容差、门禁、LOD 目标）
/// 留在 TypeScript，本工程只回答"给我参数，给我顶点"。
/// </para>
/// </summary>
public static class ShapeKernel
{
    /// <summary>顶层分派：返回写入 out 的字节数；负数为错误码（不抛异常跨边界）。</summary>
    public static int Dispatch(int op, ReadOnlySpan<byte> input, Span<byte> output, out int status)
    {
        status = ShapeProtocol.StatusOk;
        try
        {
            switch (op)
            {
                case ShapeProtocol.OpPing:
                    return Ping(output, ref status);
                case ShapeProtocol.OpSampleProfile:
                    return SampleProfile(input, output, ref status);
                case ShapeProtocol.OpFitProfile:
                    return FitProfile(input, output, ref status);
                case ShapeProtocol.OpImplicitMesh:
                    return ImplicitMesh(input, output, ref status);
                default:
                    status = ShapeProtocol.StatusBadOp;
                    return 0;
            }
        }
        catch (ArgumentException)
        {
            status = ShapeProtocol.StatusInvalidInput;
            return 0;
        }
        catch (InvalidOperationException)
        {
            status = ShapeProtocol.StatusInvalidInput;
            return 0;
        }
        catch (Exception)
        {
            status = ShapeProtocol.StatusInternal;
            return 0;
        }
    }

    private static int Ping(Span<byte> output, ref int status)
    {
        var writer = new ShapeProtocol.Writer(16);
        writer.Int32(ShapeProtocol.AbiVersion);
        writer.Int32(ShapeProtocol.OpCount);
        if (writer.Length > output.Length)
        {
            status = ShapeProtocol.StatusBufferTooSmall;
            return 0;
        }

        writer.Span.CopyTo(output);
        return writer.Length;
    }

    /// <summary>
    /// 剖面采样。
    /// <para>请求载荷：<c>[int32 mode][int32 columns][int32 rows][int32 samples][float64 lowerBound][float64 rows*columns]</c></para>
    /// <para>响应载荷：<c>[int32 outRows][int32 outColumns][int32 clamped][float64 outRows*outColumns]</c></para>
    /// </summary>
    private static int SampleProfile(ReadOnlySpan<byte> input, Span<byte> output, ref int status)
    {
        if (input.Length < 16 + 8)
        {
            status = ShapeProtocol.StatusBadPayload;
            return 0;
        }

        int cursor = 0;
        var reader = new ShapeProtocol.Reader(input);
        int mode = reader.Int32(ref cursor);
        int columns = reader.Int32(ref cursor);
        int rows = reader.Int32(ref cursor);
        int samples = reader.Int32(ref cursor);
        double lowerBound = reader.Double(ref cursor);

        long payloadDoubles = (long)rows * columns;
        if (payloadDoubles <= 0 || input.Length < cursor + (payloadDoubles * 8))
        {
            status = ShapeProtocol.StatusBadPayload;
            return 0;
        }

        var controlPoints = reader.Doubles(ref cursor, (int)payloadDoubles);
        var result = ProfileSampler.Sample(mode, columns, rows, samples, lowerBound, controlPoints);

        var writer = new ShapeProtocol.Writer(12 + (result.Data.Length * 8));
        writer.Int32(result.Rows);
        writer.Int32(result.Columns);
        writer.Int32(result.Clamped);
        for (int i = 0; i < result.Data.Length; i++)
        {
            writer.Double(result.Data[i]);
        }

        if (writer.Length > output.Length)
        {
            status = ShapeProtocol.StatusBufferTooSmall;
            return 0;
        }

        writer.Span.CopyTo(output);
        return writer.Length;
    }

    /// <summary>
    /// 剖面反解。
    /// <para>请求载荷：<c>[int32 siteCount][int32 targetCount][int32 maxIter][f64 lambda][f64 lowerBound][f64 siteT*siteCount][f64 targetT*targetCount][f64 targetV*targetCount]</c></para>
    /// <para>响应载荷：<c>[int32 siteCount][int32 clamped][int32 free][f64 rms][f64 maxAbs][f64 lambdaEffective][f64 sites*siteCount][f64 residuals*targetCount]</c></para>
    /// </summary>
    private static int FitProfile(ReadOnlySpan<byte> input, Span<byte> output, ref int status)
    {
        if (input.Length < 32)
        {
            status = ShapeProtocol.StatusBadPayload;
            return 0;
        }

        int cursor = 0;
        var reader = new ShapeProtocol.Reader(input);
        int siteCount = reader.Int32(ref cursor);
        int targetCount = reader.Int32(ref cursor);
        int maxIterations = reader.Int32(ref cursor);
        double lambda = reader.Double(ref cursor);
        double lowerBound = reader.Double(ref cursor);

        if (siteCount < 2 || targetCount < 2)
        {
            status = ShapeProtocol.StatusInvalidInput;
            return 0;
        }

        long needDoubles = (long)siteCount + (2L * targetCount);
        if (input.Length < cursor + (needDoubles * 8))
        {
            status = ShapeProtocol.StatusBadPayload;
            return 0;
        }

        var siteT = reader.Doubles(ref cursor, siteCount);
        var targetT = reader.Doubles(ref cursor, targetCount);
        var targetV = reader.Doubles(ref cursor, targetCount);

        var result = ProfileFit.Fit(siteT, targetT, targetV, lambda, lowerBound, maxIterations);

        var writer = new ShapeProtocol.Writer(12 + 24 + ((result.Sites.Length + result.Residuals.Length) * 8));
        writer.Int32(result.Sites.Length);
        writer.Int32(result.ClampedSites);
        writer.Int32(result.FreeSites);
        writer.Double(result.Rms);
        writer.Double(result.MaxAbsResidual);
        writer.Double(result.LambdaEffective);
        for (int i = 0; i < result.Sites.Length; i++)
        {
            writer.Double(result.Sites[i]);
        }

        for (int i = 0; i < result.Residuals.Length; i++)
        {
            writer.Double(result.Residuals[i]);
        }

        if (writer.Length > output.Length)
        {
            status = ShapeProtocol.StatusBufferTooSmall;
            return 0;
        }

        writer.Span.CopyTo(output);
        return writer.Length;
    }

    /// <summary>
    /// 隐式装配：基本体列表折叠成距离场，再提等值面。
    /// <para>
    /// 请求：<c>[i32 res][i32 primCount][f64 iso][f64 min*3][f64 max*3]</c>，
    /// 随后每个基本体 92 B：<c>[i32 kind][i32 op][i32 label][f64 k][f64 center*3][f64 p0..p5]</c>。
    /// </para>
    /// <para>
    /// 响应：<c>[i32 vCount][i32 triCount][f64 pos*3v][f64 nrm*3v][i32 label*v][i32 idx*3tri]</c>。
    /// 材质标签随顶点走，等于把「分区」交给场，而不是交给独立几何层——这是消灭接缝的关键一步。
    /// </para>
    /// </summary>
    private static int ImplicitMesh(ReadOnlySpan<byte> input, Span<byte> output, ref int status)
    {
        const int PrimBytes = 92;
        const int HeadBytes = 68;
        if (input.Length < HeadBytes)
        {
            status = ShapeProtocol.StatusBadPayload;
            return 0;
        }

        int cursor = 0;
        var reader = new ShapeProtocol.Reader(input);
        int res = reader.Int32(ref cursor);
        int primCount = reader.Int32(ref cursor);
        int contourPoints = reader.Int32(ref cursor);
        double iso = reader.Double(ref cursor);
        double minX = reader.Double(ref cursor);
        double minY = reader.Double(ref cursor);
        double minZ = reader.Double(ref cursor);
        double maxX = reader.Double(ref cursor);
        double maxY = reader.Double(ref cursor);
        double maxZ = reader.Double(ref cursor);

        if (primCount <= 0 || primCount > 512 || contourPoints < 0 || contourPoints > 200000)
        {
            status = ShapeProtocol.StatusInvalidInput;
            return 0;
        }

        if (input.Length < cursor + (primCount * PrimBytes) + (contourPoints * 16))
        {
            status = ShapeProtocol.StatusBadPayload;
            return 0;
        }

        var prims = new Implicit.Prim[primCount];
        for (int i = 0; i < primCount; i++)
        {
            int kind = reader.Int32(ref cursor);
            int op = reader.Int32(ref cursor);
            int label = reader.Int32(ref cursor);
            if (kind < 0 || kind > (int)Implicit.PrimKind.SectionLoft || op < 0 || op > 4)
            {
                status = ShapeProtocol.StatusInvalidInput;
                return 0;
            }

            var p = new Implicit.Prim
            {
                Kind = (Implicit.PrimKind)kind,
                Op = (Implicit.BlendOp)op,
                Label = label,
                K = reader.Double(ref cursor),
                Cx = reader.Double(ref cursor),
                Cy = reader.Double(ref cursor),
                Cz = reader.Double(ref cursor),
                P0 = reader.Double(ref cursor),
                P1 = reader.Double(ref cursor),
                P2 = reader.Double(ref cursor),
                P3 = reader.Double(ref cursor),
                P4 = reader.Double(ref cursor),
                P5 = reader.Double(ref cursor),
            };
            prims[i] = p;
        }

        double[] contour = contourPoints > 0 ? reader.Doubles(ref cursor, contourPoints * 2) : Array.Empty<double>();

        var field = new Implicit.SdfField(prims, contour);
        var mesh = Implicit.SurfaceNets.Build(field, minX, minY, minZ, maxX, maxY, maxZ, res, iso);

        int v = mesh.Vertices;
        int t = mesh.Triangles;
        var writer = new ShapeProtocol.Writer(8 + (v * 52) + (t * 12));
        writer.Int32(v);
        writer.Int32(t);
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            writer.Double(mesh.Positions[i]);
        }

        for (int i = 0; i < mesh.Normals.Length; i++)
        {
            writer.Double(mesh.Normals[i]);
        }

        for (int i = 0; i < mesh.Labels.Length; i++)
        {
            writer.Int32(mesh.Labels[i]);
        }

        for (int i = 0; i < mesh.Indices.Length; i++)
        {
            writer.Int32(mesh.Indices[i]);
        }

        if (writer.Length > output.Length)
        {
            status = ShapeProtocol.StatusBufferTooSmall;
            return 0;
        }

        writer.Span.CopyTo(output);
        return writer.Length;
    }
}
