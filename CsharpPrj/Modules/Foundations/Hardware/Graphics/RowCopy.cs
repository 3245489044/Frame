using System;
using System.Buffers;
using System.Runtime.InteropServices;

namespace Modules.Hardware.Graphics;

/// <summary>
/// 带行填充的逐行块拷贝与行距充分性判据的唯一实现（载体中立，BCL-only，不使用 unsafe）。
/// <para>判据：源行距、目标行距都必须不小于单行字节数。不满足时显式失败（抛），
/// 不允许按「小行距」步进把行写穿到相邻行或缓冲尾部之外（原生越界写）。</para>
/// <para>托管侧只经 <c>byte[]</c> 与 <c>Marshal.Copy</c> 的数组重载交互：
/// BCL 没有 <see cref="IntPtr"/> → <see cref="IntPtr"/> 的直拷重载，该组合按行经租用行缓冲中转，
/// 字节结果与整块直拷完全一致。</para>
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
        byte[] destination,
        int destinationPitch,
        int rowBytes,
        int height)
    {
        if (height <= 0)
            return;

        Validate(sourcePitch, destinationPitch, rowBytes);

        if (sourcePitch == rowBytes && destinationPitch == rowBytes)
        {
            Marshal.Copy(source, destination, 0, rowBytes * height);
            return;
        }

        for (var y = 0; y < height; y++)
            Marshal.Copy(Offset(source, (long)y * sourcePitch), destination, y * destinationPitch, rowBytes);
    }

    /// <summary>托管缓冲 → 原生内存。</summary>
    public static void Copy(
        byte[] source,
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
            Marshal.Copy(source, 0, destination, rowBytes * height);
            return;
        }

        for (var y = 0; y < height; y++)
            Marshal.Copy(source, y * sourcePitch, Offset(destination, (long)y * destinationPitch), rowBytes);
    }

    /// <summary>
    /// 原生内存 → 原生内存。
    /// <para>BCL 无 <see cref="IntPtr"/> → <see cref="IntPtr"/> 直拷：按行经租用行缓冲中转，
    /// 每次调用只租一行（不做整块租用，避免为一次上载临时占用与纹理等大的缓冲）。</para>
    /// </summary>
    public static void Copy(
        IntPtr source,
        int sourcePitch,
        IntPtr destination,
        int destinationPitch,
        int rowBytes,
        int height)
    {
        if (height <= 0)
            return;

        Validate(sourcePitch, destinationPitch, rowBytes);

        var rowBuffer = ArrayPool<byte>.Shared.Rent(rowBytes);
        try
        {
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(Offset(source, (long)y * sourcePitch), rowBuffer, 0, rowBytes);
                Marshal.Copy(rowBuffer, 0, Offset(destination, (long)y * destinationPitch), rowBytes);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rowBuffer);
        }
    }

    private static IntPtr Offset(IntPtr pointer, long bytes) => new(pointer.ToInt64() + bytes);
}
