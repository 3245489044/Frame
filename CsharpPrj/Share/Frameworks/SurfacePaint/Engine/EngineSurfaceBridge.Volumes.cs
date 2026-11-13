#nullable enable

// 线格式单源在 Plate（SurfaceVolumeContract）：本文件只保留写侧段生命周期与失败分类。
// 全局别名只为既有调用面（EngineSurfaceBridge.cs / .Batch.cs / SurfaceEngineVolumes.cs / SurfaceEngineFramePump.cs）保留名字，
// 不是第二份声明。
global using SurfaceVolumeBandContract = MathematicalAlgorithms.Surface.SurfaceVolumeContract;
global using EngineSurfaceVolume = MathematicalAlgorithms.Surface.SurfaceVolumeWire;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MathematicalAlgorithms.Surface;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 体积带写侧失败分类码（读侧原样透出到 <c>reason</c>，不许压平成一个 <c>unwritable</c>）：
/// <list type="bullet">
/// <item><description><c>section</c>：段创建失败（命名冲突 / 会话权限 / 句柄耗尽），带异常类型与 Win32 码。</description></item>
/// <item><description><c>capacity</c>：段尺寸小于「64B 头 + 条数 × 48B」。</description></item>
/// <item><description><c>view</c>：映射视图取不到（含对齐违规、视图已释放）。</description></item>
/// <item><description><c>write</c>：视图内落笔失败。</description></item>
/// <item><description><c>overflow</c>：条数超过 <see cref="SurfaceVolumeBandContract.MaxVolumes"/>（不截断）。</description></item>
/// </list>
/// <para><c>count=0</c> 不是失败：合法空集必须写成功（只落 64B 头）。</para>
/// </summary>
internal static class SurfaceVolumeBandCodes
{
    public const string Section = "volume-band-section";
    public const string Capacity = "volume-band-capacity";
    public const string View = "volume-band-view";
    public const string Write = "volume-band-write";
    public const string Overflow = "volume-band-overflow";
}

public static partial class EngineSurfaceBridge
{
    /// <summary>体积带命名段池（按条数；与 items / 输出帧段同一套 InUse + LRU 纪律）。</summary>
    private static readonly Dictionary<int, SharedSection> _volumeSections = new();

    /// <summary>帧序号：items 头 <c>TokenA</c> 与本帧体积带 <c>FrameSequence</c> 必须同值（一致性判据）。</summary>
    private static long _frameSequence;

    private static ulong NextFrameSequence() => (ulong)Interlocked.Increment(ref _frameSequence);

    private static SharedSection? AcquireVolumeSection(int volumeCount, out string error)
    {
        error = string.Empty;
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
        var section = CreateSection(SurfaceVolumeBandContract.ShmPrefix + "in_", length, out _, out var failure);
        if (section is null)
        {
            error = SurfaceVolumeBandCodes.Section + ":" + failure;
        }

        return section;
    }

    /// <summary>
    /// 写体积带：头（未提交）→ 载荷 → 头（提交 + token）。任一步失败 ⇒ false 并给出**分类码 + 实际错误**，
    /// 调用方显式降级（不得静默按「无体积」继续）。
    /// <para><b>为什么载荷要单独开视图</b>：<see cref="MemoryMappedViewAccessor.WriteArray{T}"/> 要求视图内位置是
    /// <c>sizeof(T)</c> 的整数倍；载荷起点 <c>HeaderSize=64</c> 与 48 字节元素互质于 64 % 48 = 16，
    /// 直接在头视图里写必然抛 <c>ArgumentException</c>（且 <c>count=0</c> 也会抛）。从 64 起另开视图后
    /// 写入位置恒为 0，对齐成立。</para>
    /// </summary>
    private static bool TryWriteVolumeBand(
        SharedSection section, IReadOnlyList<EngineSurfaceVolume> volumes,
        ulong frameSequence, out ulong bandToken, out string error)
    {
        bandToken = 0UL;
        error = string.Empty;
        var count = volumes.Count;
        var length = SurfaceVolumeBandContract.HeaderSize
                     + count * SurfaceVolumeBandContract.VolumeSize;
        if (section.Mapping is null)
        {
            error = SurfaceVolumeBandCodes.Section + ":view-disposed";
            return false;
        }

        if (section.Length < length)
        {
            error = SurfaceVolumeBandCodes.Capacity + ":" + section.Length + "<" + length;
            return false;
        }

        try
        {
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

            using (var headerView = section.Mapping.CreateViewAccessor(
                       0, SurfaceVolumeBandContract.HeaderSize, MemoryMappedFileAccess.Write))
            {
                headerView.Write(0, ref header);
            }

            if (count > 0)
            {
                var buffer = ArrayPool<EngineSurfaceVolume>.Shared.Rent(count);
                try
                {
                    for (var i = 0; i < count; i++) buffer[i] = volumes[i];
                    bandToken = SurfaceVolumeBandContract.Hash(buffer.AsSpan(0, count));

                    // 载荷视图从 64 起：视图内位置 0 与元素尺寸对齐（见方法注释）。
                    using var payload = section.Mapping.CreateViewAccessor(
                        SurfaceVolumeBandContract.HeaderSize,
                        count * SurfaceVolumeBandContract.VolumeSize,
                        MemoryMappedFileAccess.Write);
                    payload.WriteArray(0, buffer, 0, count);
                }
                finally
                {
                    ArrayPool<EngineSurfaceVolume>.Shared.Return(buffer);
                }
            }
            else
            {
                bandToken = SurfaceVolumeBandContract.Hash(ReadOnlySpan<EngineSurfaceVolume>.Empty);
            }

            header.BandToken = bandToken;
            // 提交标记必须在载荷之后落：读侧见到它才认为这一帧完整。
            header.Commit = SurfaceVolumeBandContract.Committed;
            using (var commitView = section.Mapping.CreateViewAccessor(
                       0, SurfaceVolumeBandContract.HeaderSize, MemoryMappedFileAccess.Write))
            {
                commitView.Write(0, ref header);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = DescribeFailure(ex);
            return false;
        }
    }

    /// <summary>失败分类：视图/映射类 ⇒ <c>view</c>，其余落笔失败 ⇒ <c>write</c>，并带异常类型 + Win32 码。</summary>
    private static string DescribeFailure(Exception ex)
    {
        var code = ex is ArgumentException or ObjectDisposedException
            ? SurfaceVolumeBandCodes.View
            : SurfaceVolumeBandCodes.Write;
        var win32 = Marshal.GetLastWin32Error();
        return code + ":" + ex.GetType().Name + ":hr=0x" + ex.HResult.ToString("X8", CultureInfo.InvariantCulture)
               + ":win32=0x" + win32.ToString("X8", CultureInfo.InvariantCulture) + ":" + ex.Message;
    }

    /// <summary>池不可用时的一次性段（正确性优先；调用方负责释放）。</summary>
    private static MemoryMappedFile? WriteVolumeBandOneShot(
        IReadOnlyList<EngineSurfaceVolume> volumes, ulong frameSequence,
        out string name, out ulong bandToken, out string error)
    {
        name = string.Empty;
        bandToken = 0UL;
        error = string.Empty;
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
            if (!TryWriteVolumeBand(section, volumes, frameSequence, out bandToken, out var writeError))
            {
                mapping.Dispose();
                error = writeError;
                return null;
            }

            name = sectionName;
            return mapping;
        }
        catch (Exception ex)
        {
            mapping?.Dispose();
            error = SurfaceVolumeBandCodes.Section + ":" + ex.GetType().Name + ":hr=0x"
                    + ex.HResult.ToString("X8", CultureInfo.InvariantCulture)
                    + ":win32=0x" + Marshal.GetLastWin32Error().ToString("X8", CultureInfo.InvariantCulture)
                    + ":" + ex.Message;
            return null;
        }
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
