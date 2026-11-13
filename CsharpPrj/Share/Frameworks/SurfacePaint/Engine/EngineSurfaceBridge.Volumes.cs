#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 旁带体积带（<c>volumes[]</c>）的线格式：与 56B 绘制项**并行**的一段，自己的头、自己的布局。
/// <para><b>为什么不并进 item</b>：一个体积需 12 个 4 字节字段（48B），item 的 8 字节余量装不下；
/// 改 item 布局会连带双端 <c>ItemSize</c> 断言与 PublicApi 基线。旁带是既有方向（玻璃契约已写明
/// 「穿透光学参数不进 b0 Params」）。</para>
/// <para><b>单位</b>：全链 DIP（头里的 <see cref="UnitMarkerDip"/> 是唯一单位判据）。σ 为 1/DIP。
/// <b>本链路不做 cm↔DIP 换算</b>：世界侧唯一换算口是 <c>PenetrationUnits.CmPerDip = 2.54/96</c>
/// （值场 1/cm → 1/DIP，供世界遮挡）；另一条 <c>0.6 cm/DIP</c> 的 UI→世界映射只用于**位置**
/// （x→X, y→Z, z→Y），拿它换 σ/厚度会得到 22.68 倍的静默错值。</para>
/// <para><b>就绪判据</b>：写侧先落 <c>Commit=0</c> 的头，写完载荷、算完 <c>BandToken</c> 后再落
/// <c>Commit=Committed</c>；读侧只认 <c>Commit</c> 闭合且 token 自洽的段（半帧 ⇒ 整帧拒绝，不部分采用）。</para>
/// </summary>
internal static class SurfaceVolumeBandContract
{
    /// <summary>体积带 magic（'WSFV'，与绘制面 'WFSD' / 输出面 'WFSF' 同一族）。</summary>
    public const uint Magic = 0x56465357;

    /// <summary>体积带线格式版本：字段语义/布局变化才升。</summary>
    public const ushort Version = 1;

    /// <summary>体积带头字节数。</summary>
    public const int HeaderSize = 64;

    /// <summary>单体体积字节数（12 × 4B；布局断言见 <see cref="Validate"/>）。</summary>
    public const int VolumeSize = 48;

    /// <summary>单帧体积上限（超限显式失败，不静默截断）。</summary>
    public const int MaxVolumes = 4096;

    /// <summary>单位标记：DIP（'D','I','P','\0'）。读侧据此拒绝别的单位，禁止按名字猜。</summary>
    public const uint UnitMarkerDip = 0x00504944;

    /// <summary>提交标记（'C','M','I','T'）：读侧只读已提交的段（<c>0</c> = 正在写，必须整帧拒绝）。</summary>
    public const uint Committed = 0x544D4943;

    /// <summary>体积带共享内存前缀。</summary>
    public const string ShmPrefix = "Local\\WF_SurfaceVolume_";

    /// <summary>启动自检：布局/常量一致才允许运行（与 <c>SurfaceFrameContract.Validate</c> 同一职责）。</summary>
    public static void Validate()
    {
        if (Marshal.SizeOf<SurfaceVolumeBandHeader>() != HeaderSize)
        {
            throw new InvalidOperationException(
                $"SurfaceVolumeBandHeader 布局漂移：期望 {HeaderSize} 字节，实际 {Marshal.SizeOf<SurfaceVolumeBandHeader>()} 字节");
        }

        if (Marshal.SizeOf<EngineSurfaceVolume>() != VolumeSize)
        {
            throw new InvalidOperationException(
                $"EngineSurfaceVolume 布局漂移：期望 {VolumeSize} 字节，实际 {Marshal.SizeOf<EngineSurfaceVolume>()} 字节");
        }
    }
}

/// <summary>体积带共享内存头部（64 字节；载荷紧随其后）。</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct SurfaceVolumeBandHeader
{
    public uint Magic;
    public ushort Version;
    public ushort VolumeSize;
    public uint UnitMarker;
    public int Count;
    public ulong FrameSequence;
    public ulong BandToken;
    public uint Commit;
    public uint Reserved0;
    public ulong Reserved1;
    public ulong Reserved2;
    public ulong Reserved3;
}

/// <summary>
/// 一条体积的线格式载荷（48 字节，全 DIP）。
/// <para><see cref="ItemIndex"/> 是归属（本卡内第几个绘制项/卡）；<see cref="TintArgb"/> 是按 sRGB8 传输的
/// 介质色（A 未用），线性化解码只发生在装配侧一次（<c>LinearColor.FromSrgb8</c>），禁在两侧各解一次。</para>
/// <para>Field order 是双端事实：Host 侧镜像结构同名同序，靠 <c>VolumeSize</c> + token 拒绝漂移。</para>
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct EngineSurfaceVolume
{
    public int ItemIndex;
    public float MinXDip;
    public float MinYDip;
    public float MaxXDip;
    public float MaxYDip;
    public float NearDepthDip;
    public float FarDepthDip;
    public float ThicknessDip;
    public float CornerRadiusDip;
    public float SigmaPerDip;
    public float Ior;
    public int TintArgb;
}

public static partial class EngineSurfaceBridge
{
    /// <summary>体积带命名段池（按条数；与 items / 输出帧段同一套 InUse + LRU 纪律）。</summary>
    private static readonly Dictionary<int, SharedSection> _volumeSections = new();

    /// <summary>帧序号：items 头 <c>TokenA</c> 与本帧体积带 <c>FrameSequence</c> 必须同值（一致性判据）。</summary>
    private static long _frameSequence;

    private static ulong NextFrameSequence() => (ulong)Interlocked.Increment(ref _frameSequence);

    private static SharedSection? AcquireVolumeSection(int volumeCount)
    {
        lock (_sectionGate)
        {
            if (_volumeSections.TryGetValue(volumeCount, out var pooled) && !pooled.InUse)
            {
                pooled.InUse = true;
                pooled.LastUseMs = Environment.TickCount64;
                return pooled;
            }
        }

        var length = SurfaceVolumeBandContract.HeaderSize
                     + volumeCount * SurfaceVolumeBandContract.VolumeSize;
        return CreateSection(SurfaceVolumeBandContract.ShmPrefix + "in_", length, out _);
    }

    /// <summary>
    /// 写体积带：头（未提交）→ 载荷 → 头（提交 + token）。任一步失败 ⇒ false，调用方**显式降级**。
    /// </summary>
    private static bool TryWriteVolumeBand(
        SharedSection section, IReadOnlyList<EngineSurfaceVolume> volumes,
        ulong frameSequence, out ulong bandToken)
    {
        bandToken = 0UL;
        var count = volumes.Count;
        var length = SurfaceVolumeBandContract.HeaderSize
                     + count * SurfaceVolumeBandContract.VolumeSize;
        if (section.Mapping is null || section.Length < length) return false;

        try
        {
            using var view = section.Mapping.CreateViewAccessor(0, section.Length, MemoryMappedFileAccess.Write);
            var header = new SurfaceVolumeBandHeader
            {
                Magic = SurfaceVolumeBandContract.Magic,
                Version = SurfaceVolumeBandContract.Version,
                VolumeSize = SurfaceVolumeBandContract.VolumeSize,
                UnitMarker = SurfaceVolumeBandContract.UnitMarkerDip,
                Count = count,
                FrameSequence = frameSequence,
                Commit = 0,
            };
            view.Write(0, ref header);

            var buffer = ArrayPool<EngineSurfaceVolume>.Shared.Rent(count);
            try
            {
                for (var i = 0; i < count; i++) buffer[i] = volumes[i];
                view.WriteArray(SurfaceVolumeBandContract.HeaderSize, buffer, 0, count);

                bandToken = HashVolumes(buffer.AsSpan(0, count));
                header.BandToken = bandToken;
                // 提交标记必须在载荷之后落：读侧见到它才认为这一帧完整。
                header.Commit = SurfaceVolumeBandContract.Committed;
                view.Write(0, ref header);
                return true;
            }
            finally
            {
                ArrayPool<EngineSurfaceVolume>.Shared.Return(buffer);
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>池不可用时的一次性段（正确性优先；调用方负责释放）。</summary>
    private static MemoryMappedFile? WriteVolumeBandOneShot(
        IReadOnlyList<EngineSurfaceVolume> volumes, ulong frameSequence,
        out string name, out ulong bandToken)
    {
        name = string.Empty;
        bandToken = 0UL;
        var count = volumes.Count;
        var length = SurfaceVolumeBandContract.HeaderSize
                     + count * SurfaceVolumeBandContract.VolumeSize;
        var sectionName = SurfaceVolumeBandContract.ShmPrefix + Environment.ProcessId + "_"
                          + Interlocked.Increment(ref _sequence);
        MemoryMappedFile? mapping = null;
        try
        {
            mapping = MemoryMappedFile.CreateNew(sectionName, length);
            var section = new SharedSection { Name = sectionName, Mapping = mapping, Length = length };
            if (!TryWriteVolumeBand(section, volumes, frameSequence, out bandToken))
            {
                mapping.Dispose();
                return null;
            }

            name = sectionName;
            return mapping;
        }
        catch
        {
            mapping?.Dispose();
            return null;
        }
    }

    /// <summary>帧内体积内容指纹（FNV-1a over 载荷字节）：半个帧/错段会与头里的 token 不符。</summary>
    private static ulong HashVolumes(ReadOnlySpan<EngineSurfaceVolume> volumes)
    {
        var hash = FnvOffset;
        var bytes = MemoryMarshal.AsBytes(volumes);
        for (var i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= 1099511628211UL;
        }

        return hash;
    }

    /// <summary>
    /// 协议 <c>volumes</c> 段（单卡与批量共用同一序列化）。
    /// <para>未声明/空带 ⇒ 不写该段（旧帧语义）；声明了却写不出来 ⇒ 写 <c>available:false</c>，
    /// 由读侧显式降级——**不得**静默当成「无体积」继续画。</para>
    /// </summary>
    private static void AppendVolumeBandField(
        StringBuilder builder, string shm, int count, ulong sequence, ulong bandToken,
        string unavailable)
    {
        if (!string.IsNullOrEmpty(unavailable))
        {
            builder.Append(",\"volumes\":{\"available\":false,\"reason\":\"")
                .Append(Escape(unavailable)).Append("\"}");
            return;
        }

        if (string.IsNullOrEmpty(shm)) return;

        builder.Append(",\"volumes\":{\"shm\":\"").Append(Escape(shm)).Append('"')
            .Append(",\"count\":").Append(count)
            .Append(",\"seq\":").Append(sequence)
            .Append(",\"unit\":\"dip\"")
            .Append(",\"token\":\"").Append(bandToken.ToString("x16", CultureInfo.InvariantCulture))
            .Append("\"}");
    }
}
