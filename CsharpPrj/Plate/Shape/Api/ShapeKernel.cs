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
}
