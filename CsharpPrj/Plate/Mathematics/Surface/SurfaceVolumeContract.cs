#nullable enable

using System;
using System.Runtime.InteropServices;

namespace MathematicalAlgorithms.Surface;

/// <summary>
/// 体积带（<c>volumes[]</c>）线格式契约：写侧（<c>Share.SurfacePaint</c>）与读侧（Engine Host）<b>唯一事实源</b>。
/// <para>只描述字节：常量、头/载荷布局、内容指纹、布局断言。共享内存句柄留在各自进程侧，
/// 读侧的失败分类码是消费方口径，也不进本契约。</para>
/// <para>布局/常量任一改动都要求双端同版发布：读侧见到 <see cref="Version"/> / <see cref="VolumeSize"/>
/// 不符即整帧拒绝（不部分采用）。</para>
/// <para><b>为什么不并进绘制项</b>：一个体积需 12 个 4 字节字段（48B），56B 绘制项的 8 字节余量装不下。</para>
/// <para><b>单位</b>：全链 DIP（头里的 <see cref="UnitMarkerDip"/> 是唯一单位判据），σ 为 1/DIP。
/// <b>本链路不做 cm↔DIP 换算</b>：世界侧唯一换算口是 <c>PenetrationUnits.ScreenCmPerDip = 2.54/96</c>
/// （值场 1/cm → 1/DIP）；另一条 <c>0.6 cm/DIP</c> 的 UI→世界映射只用于位置（x→X, y→Z, z→Y），
/// 拿它换 σ/厚度会得到 22.68 倍的静默错值。</para>
/// <para><b>就绪判据</b>：写侧先落 <c>Commit=0</c> 的头，写完载荷、算完 <c>BandToken</c> 后再落
/// <c>Commit=<see cref="Committed"/></c>；读侧只认 <c>Commit</c> 闭合且 token 自洽的段（半帧 ⇒ 整帧拒绝）。</para>
/// </summary>
public static class SurfaceVolumeContract
{
    /// <summary>体积带 magic（'WSFV'，与绘制面 'WFSD' / 输出面 'WFSF' 同一族）。</summary>
    public const uint Magic = 0x56465357;

    /// <summary>体积带线格式版本：字段语义/布局变化才升。</summary>
    public const ushort Version = 1;

    /// <summary>体积带头字节数（布局断言见 <see cref="Validate"/>）。</summary>
    public const int HeaderSize = 64;

    /// <summary>单体体积字节数（12 × 4B）。</summary>
    public const int VolumeSize = 48;

    /// <summary>单帧体积上限（超限显式失败，不静默截断）。</summary>
    public const int MaxVolumes = 4096;

    /// <summary>单位标记：DIP（'D','I','P','\0'）。读侧据此拒绝别的单位，禁止按名字猜。</summary>
    public const uint UnitMarkerDip = 0x00504944;

    /// <summary>提交标记（'C','M','I','T'）：<c>0</c> = 正在写，读侧必须整帧拒绝。</summary>
    public const uint Committed = 0x544D4943;

    /// <summary>体积带共享内存前缀。</summary>
    public const string ShmPrefix = "Local\\WF_SurfaceVolume_";

    /// <summary>FNV-1a 64 位偏移基。</summary>
    public const ulong Fnv1aOffsetBasis = 14695981039346656037UL;

    /// <summary>FNV-1a 64 位素数。</summary>
    public const ulong Fnv1aPrime = 1099511628211UL;

    /// <summary>启动自检：布局/常量一致才允许运行（与 <c>SurfaceFrameContract.Validate</c> 同一职责）。</summary>
    public static void Validate()
    {
        var headerSize = Marshal.SizeOf<SurfaceVolumeBandHeader>();
        if (headerSize != HeaderSize)
        {
            throw new InvalidOperationException(
                $"SurfaceVolumeBandHeader 布局漂移：期望 {HeaderSize} 字节，实际 {headerSize} 字节");
        }

        var volumeSize = Marshal.SizeOf<SurfaceVolumeWire>();
        if (volumeSize != VolumeSize)
        {
            throw new InvalidOperationException(
                $"SurfaceVolumeWire 布局漂移：期望 {VolumeSize} 字节，实际 {volumeSize} 字节");
        }
    }

    /// <summary>帧内体积内容指纹（FNV-1a over 载荷字节）：半个帧/错段会与头里的 token 不符。</summary>
    public static ulong Hash(ReadOnlySpan<SurfaceVolumeWire> volumes)
    {
        var hash = Fnv1aOffsetBasis;
        var bytes = MemoryMarshal.AsBytes(volumes);
        for (var i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= Fnv1aPrime;
        }

        return hash;
    }
}

/// <summary>体积带共享内存头部（64 字节；载荷紧随其后）。</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SurfaceVolumeBandHeader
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
/// <para>字段序是双端事实：两侧共用本结构，漂移由 <see cref="SurfaceVolumeContract.VolumeSize"/>
/// + token 拒绝。</para>
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SurfaceVolumeWire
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
