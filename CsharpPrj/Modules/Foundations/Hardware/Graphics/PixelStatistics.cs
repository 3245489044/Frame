using System;
using System.Runtime.InteropServices;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 回读像素的格式码：只区分「4 × float32 直接取值」与「4 × uint8 归一化」两种口径。
/// <para>后端负责把自己的格式映射到本枚举（映射只在调用点发生一次），归约不认任何平台枚举。</para>
/// </summary>
public enum PixelFormatCode
{
    /// <summary>每像素 16 字节，四通道按 float32 直接取（值可超过 1）。</summary>
    Rgba32Float = 0,

    /// <summary>每像素 4 字节，通道值 = 字节 / 255f（float 除法，不先转 double）。</summary>
    Rgba8UNorm = 1,
}

/// <summary>
/// 像素通道统计的归约结果：四通道 min/max/avg（归一化 0..1）与采样点数。
/// <para><see cref="Samples"/> = 0 表示一个像素都没采到；零样本怎么处理由调用方判定，
/// 本类型不替调用方把「没采到」和「全黑」压平成同一组零值。</para>
/// </summary>
public readonly record struct PixelStatistics(
    int Samples,
    float MinR, float MaxR, float AvgR,
    float MinG, float MaxG, float AvgG,
    float MinB, float MaxB, float AvgB,
    float MinA, float MaxA, float AvgA)
{
    /// <summary>
    /// 纯归约：在行视图上按 <paramref name="sampleStep"/> 等距采样，聚合四通道 min/max/avg。
    /// <para>输入是已映射的整块视图与行跨距（字节计），不持有资源、不做 IO、不认后端类型；
    /// 行跨距的充分性由调用方保证（越界读取会被 <see cref="ReadOnlySpan{T}"/> 的切片检查拦下）。</para>
    /// <para>min 以 1 起步、max 以 0 起步、avg 的分母是采样点数：这三条是既有回读口径，
    /// 本方法只做等价承载，语义变更需单独裁决。</para>
    /// </summary>
    public static PixelStatistics Reduce(
        ReadOnlySpan<byte> rows,
        int rowPitch,
        int width,
        int height,
        PixelFormatCode format,
        int sampleStep)
    {
        if (sampleStep <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleStep), sampleStep, "采样步长必须为正");

        const int channels = 4;
        bool isFloat = format == PixelFormatCode.Rgba32Float;
        int bytesPerPixel = isFloat ? channels * sizeof(float) : channels;

        var min = new[] { 1f, 1f, 1f, 1f };
        var max = new float[channels];
        var sum = new double[channels];
        int samples = 0;

        for (int y = 0; y < height; y += sampleStep)
        {
            var row = rows.Slice(y * rowPitch);
            for (int x = 0; x < width; x += sampleStep)
            {
                int offset = x * bytesPerPixel;
                for (int c = 0; c < channels; c++)
                {
                    float value = isFloat
                        ? MemoryMarshal.Read<float>(row.Slice(offset + c * sizeof(float)))
                        : row[offset + c] / 255f;

                    sum[c] += value;
                    min[c] = MathF.Min(min[c], value);
                    max[c] = MathF.Max(max[c], value);
                }

                samples++;
            }
        }

        if (samples == 0)
            return default;

        return new PixelStatistics(
            samples,
            min[0], max[0], (float)(sum[0] / samples),
            min[1], max[1], (float)(sum[1] / samples),
            min[2], max[2], (float)(sum[2] / samples),
            min[3], max[3], (float)(sum[3] / samples));
    }
}
