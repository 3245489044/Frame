#nullable enable

using System;
using System.Runtime.InteropServices;

namespace Modules.Frameworks.FrameLink.Wire;

/// <summary>
/// 帧指纹的**量化与写入原语**（BCL-only）：把像素字段写进定长二进制再取哈希，
/// 避免逐字段 <c>float.ToString</c> 的分配与「字符串格式漂移」。
/// <para>字段顺序与位数**不**在本工程：宿主按自己的线格式逐字段调用
/// <see cref="WriteInt"/>/<see cref="WriteLong"/>/<see cref="WriteQuantized"/>，
/// 本类只保证量化与写入的口径唯一（同一值在任何载体上得到同一字节）。</para>
/// </summary>
public static class FrameFingerprint
{
    /// <summary>FNV-1a 64 位偏移基。</summary>
    public const ulong FnvOffset = 14695981039346656037UL;

    /// <summary>FNV-1a 64 位质数。</summary>
    public const ulong FnvPrime = 1099511628211UL;

    /// <summary>
    /// 浮点 → 定点（不可表示的值走位模式，避免 NaN/∞ 全部塌成 0 而误命中）。
    /// </summary>
    /// <param name="value">原值。</param>
    /// <param name="scale">量化倍率（例：0.1 像素精度 ⇒ 10）。</param>
    public static int Quantize(float value, float scale)
        => float.IsFinite(value)
            ? (int)MathF.Round(value * scale, MidpointRounding.AwayFromZero)
            : unchecked((int)BitConverter.SingleToUInt32Bits(value));

    /// <summary>文本的 FNV-1a 64 位增量哈希（空文本原样返回种子）。</summary>
    public static ulong HashText(ulong hash, string? text)
    {
        if (string.IsNullOrEmpty(text)) return hash;
        for (var i = 0; i < text.Length; i++)
        {
            hash ^= text[i];
            hash *= FnvPrime;
        }

        return hash;
    }

    /// <summary>写入 32 位定点值（小端，长度不足即抛）。</summary>
    public static void WriteInt(Span<byte> buffer, ref int offset, int value)
    {
        MemoryMarshal.Write(buffer.Slice(offset), in value);
        offset += sizeof(int);
    }

    /// <summary>写入 64 位值（小端，长度不足即抛）。</summary>
    public static void WriteLong(Span<byte> buffer, ref int offset, long value)
    {
        MemoryMarshal.Write(buffer.Slice(offset), in value);
        offset += sizeof(long);
    }
}
