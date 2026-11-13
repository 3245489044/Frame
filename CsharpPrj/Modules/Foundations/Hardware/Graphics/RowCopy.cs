using System;
using System.Runtime.InteropServices;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 带行填充的逐行块拷贝与行距充分性判据的唯一实现（载体中立，BCL-only）。
/// <para>判据：源行距、目标行距都必须不小于单行字节数。不满足时显式失败（抛），
/// 不允许按「小行距」步进把行写穿到相邻行或缓冲尾部之外（原生越界写）。</para>
/// <para>原生缓冲以 <see cref="IntPtr"/> 表达、托管缓冲以 <see cref="Span{T}"/> 表达，
/// 三种组合共用同一判据与同一整块/逐行退化规则，不需要 unsafe。</para>
/// </summary>
public static class RowCopy
{
    /// <summary>行距充分性判据（唯一判据出口）。</summary>
    public static void Validate(int sourcePitch, int destinationPitch, int rowBytes)
    {
        if (rowBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(rowBytes), rowBytes, "单行字节数必须为正");

        if (sourcePitch < rowBytes)
            throw new ArgumentOutOfRangeException(
                nameof(sourcePitch), sourcePitch, $"源行距不足：rowBytes={rowBytes}");

        if (destinationPitch < rowBytes)
            throw new ArgumentOutOfRangeException(
                nameof(destinationPitch), destinationPitch, $"目标行距不足：rowBytes={rowBytes}");
    }

    /// <summary>原生内存 → 托管缓冲。</summary>
    public static void Copy(
        IntPtr source,
        int sourcePitch,
        Span<byte> destination,
        int destinationPitch,
        int rowBytes,
        int height)
    {
        if (height <= 0)
            return;

        Validate(sourcePitch, destinationPitch, rowBytes);

        if (sourcePitch == rowBytes && destinationPitch == rowBytes)
        {
            Marshal.Copy(source, destination[..(rowBytes * height)]);
            return;
        }

        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(
                Offset(source, (long)y * sourcePitch),
                destination.Slice(y * destinationPitch, rowBytes));
        }
    }

    /// <summary>托管缓冲 → 原生内存。</summary>
    public static void Copy(
        ReadOnlySpan<byte> source,
        int sourcePitch,
        IntPtr destination,
        int destinationPitch,
        int rowBytes,
        int height)
    {
        if (height <= 0)
            return;

        Validate(sourcePitch, destinationPitch, rowBytes);

        if (sourcePitch == rowBytes && destinationPitch == rowBytes)
        {
            Marshal.Copy(source[..(rowBytes * height)], destination);
            return;
        }

        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(
                source.Slice(y * sourcePitch, rowBytes),
                Offset(destination, (long)y * destinationPitch));
        }
    }

    /// <summary>托管缓冲 → 托管缓冲（无原生指针参与，零中间副本）。</summary>
    public static void Copy(
        ReadOnlySpan<byte> source,
        int sourcePitch,
        Span<byte> destination,
        int destinationPitch,
        int rowBytes,
        int height)
    {
        if (height <= 0)
            return;

        Validate(sourcePitch, destinationPitch, rowBytes);

        if (sourcePitch == rowBytes && destinationPitch == rowBytes)
        {
            source[..(rowBytes * height)].CopyTo(destination);
            return;
        }

        for (var y = 0; y < height; y++)
            source.Slice(y * sourcePitch, rowBytes).CopyTo(destination.Slice(y * destinationPitch));
    }

    private static IntPtr Offset(IntPtr pointer, long bytes) => new(pointer.ToInt64() + bytes);
}
