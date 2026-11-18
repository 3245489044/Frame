#nullable enable

using System;
using System.Buffers.Binary;

namespace Modules.Frameworks.Frame.Capture;

/// <summary>
/// 内容签名差分（**纯函数**）：跨步抽样整窗像素，逐点比较得到「这一层是否真的落成了像素」。
/// <para>
/// 为什么这是可核对判据：主体「被尝试绘制」不是产出，「像素发生变化」才是产出。
/// 旧实现用控件计数冒充产出，导致 <c>blur(flat)=flat</c> 一类缺陷被记成成功。
/// </para>
/// <para>
/// 口径逐字保持既有实现（采样点 = 行/列按 stride 抽稀的 32 位像素值；差分 = 两版签名中不等的点数），
/// 因此搬迁前后同帧结果可对拍。输入是裸字节（BGRA 直序），本类**不引用任何图形后端**。
/// </para>
/// </summary>
public static class SignatureDiff
{
    /// <summary>
    /// 跨步像素数：把采样点数压到 ≤ <paramref name="maxSamples"/>。
    /// </summary>
    /// <param name="width">像素宽（&gt;0）。</param>
    /// <param name="height">像素高（&gt;0）。</param>
    /// <param name="maxSamples">采样点上限（&gt;0）。</param>
    public static int StrideFor(int width, int height, int maxSamples = CapturePassPolicy.DefaultMaxSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSamples);

        var stride = 1;
        while (CeilDiv(width, stride) * CeilDiv(height, stride) > maxSamples)
        {
            stride++;
        }

        return stride;
    }

    /// <summary>给定尺寸与跨步时的采样点数（= 签名长度）。</summary>
    /// <param name="width">像素宽（&gt;0）。</param>
    /// <param name="height">像素高（&gt;0）。</param>
    /// <param name="stride">跨步像素数（&gt;0）。</param>
    public static int SampleCount(int width, int height, int stride)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stride);
        return CeilDiv(width, stride) * CeilDiv(height, stride);
    }

    /// <summary>
    /// 抽稀采样（行内紧密排列：每行 <c>width × 4</c> 字节）。
    /// </summary>
    /// <param name="pixels">BGRA 像素缓冲（长度 ≥ <c>width × height × 4</c>）。</param>
    /// <param name="width">像素宽。</param>
    /// <param name="height">像素高。</param>
    /// <param name="stride">跨步像素数。</param>
    /// <param name="destination">签名目标（长度 ≥ <see cref="SampleCount"/>；不足 ⇒ 抛，禁静默截断）。</param>
    /// <returns>写入的采样点数。</returns>
    public static int Sample(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int stride,
        Span<int> destination)
        => Sample(pixels, width, height, checked(width * 4), stride, destination);

    /// <summary>
    /// 抽稀采样（显式行步长：允许行尾对齐，禁按宽度推断步长）。
    /// </summary>
    /// <param name="pixels">BGRA 像素缓冲（长度 ≥ <c>rowStrideBytes × height</c>）。</param>
    /// <param name="width">像素宽。</param>
    /// <param name="height">像素高。</param>
    /// <param name="rowStrideBytes">每行字节数（≥ <c>width × 4</c>）。</param>
    /// <param name="stride">跨步像素数。</param>
    /// <param name="destination">签名目标（长度 ≥ <see cref="SampleCount"/>）。</param>
    /// <returns>写入的采样点数。</returns>
    public static int Sample(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int rowStrideBytes,
        int stride,
        Span<int> destination)
    {
        var count = SampleCount(width, height, stride);
        var minRow = checked(width * 4);
        if (rowStrideBytes < minRow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rowStrideBytes), rowStrideBytes, $"行步长不足以容纳一行：至少 {minRow} 字节");
        }

        if (pixels.Length < checked(rowStrideBytes * height))
        {
            throw new ArgumentException(
                $"像素缓冲不足：需要 {rowStrideBytes * height} 字节，实际 {pixels.Length}", nameof(pixels));
        }

        if (destination.Length < count)
        {
            throw new ArgumentException(
                $"签名目标不足：需要 {count} 项，实际 {destination.Length}", nameof(destination));
        }

        var columns = CeilDiv(width, stride);
        var written = 0;

        for (var y = 0; y < height; y += stride)
        {
            var row = pixels.Slice(y * rowStrideBytes, minRow);
            for (var x = 0; x < width; x += stride)
            {
                destination[written++] = BinaryPrimitives.ReadInt32LittleEndian(row.Slice(x * 4, 4));
            }
        }

        // columns 与采样序一致：本行收集数 = columns；返回实际写入数（= count）。
        return written;
    }

    /// <summary>两版签名中不等的采样点数（长度不等时只比较公共前缀）。</summary>
    /// <param name="before">旧签名。</param>
    /// <param name="after">新签名。</param>
    public static int CountDifferences(ReadOnlySpan<int> before, ReadOnlySpan<int> after)
    {
        var length = Math.Min(before.Length, after.Length);
        var differing = 0;
        for (var index = 0; index < length; index++)
        {
            if (before[index] != after[index]) differing++;
        }

        return differing;
    }

    private static int CeilDiv(int value, int divisor) => (value + divisor - 1) / divisor;
}
