#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Card.Contract.Plan;
using Modules.CapabilityResolution;
using Share.Conversation.Rendering.Surface;
using SurfaceMaterial.Framework;
using UiBackend;

namespace Share.SurfacePaint.Carrier;

/// <summary>
/// 载体能力的唯一读取面：声明目录（<see cref="SurfaceContractCatalog"/>）是权威；
/// 未发布声明 ⇒ 显式 fail-closed（空能力），不再回落到各适配器自带的第二份能力表。
/// <para>物理事实优先：声明与 <see cref="SurfaceCarrierRegistry"/> 的 Pinned 合成能力冲突时，
/// 采用登记事实并计数（禁止「声明说能透」翻案，同时让冲突可观测）。</para>
/// </summary>
public static class SurfaceCarrierCapabilities
{
    private static long _unregisteredReads;
    private static long _pinnedCompositionMismatches;

    /// <summary>声明缺失导致的未登记读取次数。</summary>
    public static long UnregisteredReads => Interlocked.Read(ref _unregisteredReads);

    /// <summary>声明合成能力与 Pinned 物理事实冲突的次数。</summary>
    public static long PinnedCompositionMismatches => Interlocked.Read(ref _pinnedCompositionMismatches);

    /// <summary>读取载体能力（声明权威；缺失 ⇒ 空能力）。</summary>
    /// <param name="carrierId">载体 id。</param>
    public static CarrierCapabilitySpec Read(string carrierId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(carrierId);

        var declared = SurfaceContractCatalog.Current.Carrier(carrierId);
        if (declared is null)
        {
            Interlocked.Increment(ref _unregisteredReads);
            return Unregistered(carrierId);
        }

        var physical = SurfaceCarrierRegistry.For(carrierId);
        if (physical is { Pinned: true } && CompositionModeOf(physical.Composition) != declared.Composition)
        {
            Interlocked.Increment(ref _pinnedCompositionMismatches);
            return declared with { Composition = CompositionModeOf(physical.Composition) };
        }

        return declared;
    }

    /// <summary>未登记载体的显式空能力（所有出口/图元按 unregistered 处理）。</summary>
    /// <param name="carrierId">载体 id。</param>
    public static CarrierCapabilitySpec Unregistered(string carrierId)
        => new(
            carrierId,
            SurfaceCompositionMode.None,
            SurfaceAlphaMode.Ignore,
            SupportsOwnerDraw: false,
            SupportsGpuComposition: false,
            SupportsDesktopBackdrop: false,
            new Dictionary<UiWriteOutlet, OutletCap>(),
            new Dictionary<LayerPrimitive, PrimitiveCap>(),
            new HashSet<UiBackdropKind>());

    private static SurfaceCompositionMode CompositionModeOf(UiCarrierComposition composition) => composition switch
    {
        UiCarrierComposition.Dwm => SurfaceCompositionMode.WholeWindowDwm,
        UiCarrierComposition.Layered => SurfaceCompositionMode.LayeredWindow,
        UiCarrierComposition.Dcomp => SurfaceCompositionMode.DirectComposition,
        UiCarrierComposition.Engine => SurfaceCompositionMode.EngineComposition,
        _ => SurfaceCompositionMode.None,
    };
}
