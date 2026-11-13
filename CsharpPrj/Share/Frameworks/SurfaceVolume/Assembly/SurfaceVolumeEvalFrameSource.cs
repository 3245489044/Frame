using System;
using Share.SurfaceVolume.Eval;
using Share.SurfaceVolume.Model;
using VolumeModel = Share.SurfaceVolume.Model.SurfaceVolume;

namespace Share.SurfaceVolume.Assembly;

/// <summary>
/// 求值输入源（<see cref="ISurfaceEvalFrameSource"/> 的持有方实现）：按代次给出屏幕空间体积表 + 光学参数。
/// <para><b>代次推进</b>：卡集合/几何/声明（体现为体积字段）、视口尺寸、深度量化档、光学参数任一变化即 +1；
/// 输入未变则停在同代（表实例逐位复用，不重建）。</para>
/// <para><b>null ≠ 空表</b>：本代产不出体积 ⇒ 表为 <c>null</c>（调用方走既有整窗合成）；空表会把整屏判成 D=0。</para>
/// <para><b>旧代次查询即抛</b>：不静默回落到当前表（否则多出一种取值域）。</para>
/// <para><b>读取无锁无分配</b>：<see cref="TableOf"/> 只做一次 <see cref="Volatile.Read{T}"/>；
/// 表在代次推进时构建，发布后不可变。</para>
/// <para><b>保护集同代发布</b>：继承卡矩形随代次给出（<see cref="ProtectedRegionsOf"/>），求值端据此拒绝
/// 与继承面相交的 D≥2 tile；它进签名，所以继承集合变化本身就会推进代次。</para>
/// </summary>
public sealed class SurfaceVolumeEvalFrameSource : ISurfaceEvalFrameSource
{
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    private readonly ISurfaceVolumeFieldPort _field;
    private readonly float _depthQuantumDip;

    // 单发布者（刷新线程）写；读侧只取快照引用。快照本身不可变。
    private Snapshot _current = new(
        0, 0UL, null, SurfaceEvalParameters.Default, Array.Empty<SurfaceVolumeProtectedRegion>());

    /// <summary>构造（端口与量化档由装配方注入，单源）。</summary>
    /// <param name="field">厚度场/内距端口（内核唯一实现，Host 注入）。</param>
    /// <param name="depthQuantumDip">深度量化档 q（DIP；与模型层 <c>CompareOrder</c> 同源）。</param>
    public SurfaceVolumeEvalFrameSource(ISurfaceVolumeFieldPort field, float depthQuantumDip)
    {
        _field = field ?? throw new ArgumentNullException(nameof(field));
        if (!(depthQuantumDip > 0f) || !float.IsFinite(depthQuantumDip))
        {
            throw new ArgumentOutOfRangeException(
                nameof(depthQuantumDip), $"深度量化档必须为有限正数（{depthQuantumDip}）");
        }

        _depthQuantumDip = depthQuantumDip;
    }

    /// <inheritdoc />
    public long Generation => Volatile.Read(ref _current).Generation;

    /// <summary>
    /// 发布本代输入（单发布者）。输入签名未变 ⇒ 代次不推进、不重建表，返回 <c>false</c>。
    /// </summary>
    /// <param name="volumes">本代屏幕空间体积（整窗，非单卡）；空 ⇒ 本代放弃体积路径（表为 null）。</param>
    /// <param name="viewportWidthDip">视口宽（DIP）。</param>
    /// <param name="viewportHeightDip">视口高（DIP）。</param>
    /// <param name="parameters">本代光学参数。</param>
    /// <param name="protectedRegions">
    /// 本代受保护区域（继承卡矩形；null/空 = 无）。它们进签名：继承集合一变即推进代次，求值端不会拿旧保护集。
    /// </param>
    public bool Publish(
        ReadOnlySpan<VolumeModel> volumes,
        int viewportWidthDip,
        int viewportHeightDip,
        in SurfaceEvalParameters parameters,
        IReadOnlyList<SurfaceVolumeProtectedRegion>? protectedRegions = null)
    {
        parameters.Validate();

        var current = Volatile.Read(ref _current);
        var ordered = SortAndNumber(volumes);
        var protectedCopy = CopyProtected(protectedRegions);
        var signature = ComputeSignature(
            ordered, viewportWidthDip, viewportHeightDip, parameters, protectedCopy);
        if (current.Signature == signature) return false;

        // 表只在代次推进时构建（读取侧不复算）；空体积 ⇒ null（绝不以空表冒充满表）。
        var table = ordered.Length == 0
            ? null
            : SurfaceVolumeTable.Build(
                ordered, viewportWidthDip, viewportHeightDip, _depthQuantumDip, _field);

        Volatile.Write(ref _current, new Snapshot(
            current.Generation + 1, signature, table, parameters, protectedCopy));
        return true;
    }

    /// <summary>
    /// 本代受保护区域（继承卡矩形；空 = 无）。<b>求值端必须用它拒绝 D≥2 tile</b>：
    /// 与任一区域相交的 tile 一旦按 D≥2 覆写，区域内的继承卡已烘面会被抹掉。
    /// <para>与 <see cref="TableOf"/> 同代次契约：旧代次查询即抛；返回的内存发布后不可变、不分配。</para>
    /// </summary>
    /// <param name="generation">代次（须为当前代次）。</param>
    public ReadOnlySpan<SurfaceVolumeProtectedRegion> ProtectedRegionsOf(long generation)
        => SnapshotOf(generation).Protected;

    /// <summary>
    /// 按模型层全序排定并赋 <c>VolumeId = 表内下标</c>（表构建前唯一一次排序；序号不进签名，重排不引起缓存抖动）。
    /// </summary>
    private VolumeModel[] SortAndNumber(ReadOnlySpan<VolumeModel> volumes)
    {
        if (volumes.Length == 0) return Array.Empty<VolumeModel>();

        var source = new VolumeModel[volumes.Length];
        volumes.CopyTo(source);

        var order = new int[source.Length];
        for (var i = 0; i < order.Length; i++) order[i] = i;

        Array.Sort(order, (left, right) =>
        {
            var comparison = SurfaceVolumeVisibility.CompareOrder(
                source[left], source[right], _depthQuantumDip);
            return comparison != 0 ? comparison : left.CompareTo(right);
        });

        var sorted = new VolumeModel[source.Length];
        for (var i = 0; i < order.Length; i++) sorted[i] = source[order[i]] with { VolumeId = i };
        return sorted;
    }

    /// <inheritdoc />
    public SurfaceVolumeTable? TableOf(long generation) => SnapshotOf(generation).Table;

    /// <inheritdoc />
    public SurfaceEvalParameters ParametersOf(long generation) => SnapshotOf(generation).Parameters;

    private Snapshot SnapshotOf(long generation)
    {
        var current = Volatile.Read(ref _current);
        if (current.Generation != generation)
        {
            throw new InvalidOperationException(
                $"surface-volume:eval-frame-source-stale-generation: 请求 {generation}，当前 {current.Generation}");
        }

        return current;
    }

    /// <summary>
    /// 输入签名（64 位 FNV-1a）：体积全字段 ⊕ 视口尺寸 ⊕ 量化档 ⊕ 光学参数 ⊕ 保护集。
    /// <para>仅用于代次裁决；不参与表内容（表自己的 <c>Signature</c> 仍是内容指纹）。</para>
    /// </summary>
    private ulong ComputeSignature(
        ReadOnlySpan<VolumeModel> volumes,
        int viewportWidthDip,
        int viewportHeightDip,
        in SurfaceEvalParameters parameters,
        ReadOnlySpan<SurfaceVolumeProtectedRegion> protectedRegions)
    {
        var hash = FnvOffsetBasis;
        Mix(ref hash, (uint)viewportWidthDip);
        Mix(ref hash, (uint)viewportHeightDip);
        Mix(ref hash, BitConverter.SingleToUInt32Bits(_depthQuantumDip));
        Mix(ref hash, BitConverter.SingleToUInt32Bits(parameters.IncidentSinTheta));
        Mix(ref hash, BitConverter.SingleToUInt32Bits(parameters.SigmaPerDepthDip));
        Mix(ref hash, (uint)parameters.BlurBands);
        Mix(ref hash, (uint)volumes.Length);

        for (var i = 0; i < volumes.Length; i++)
        {
            var volume = volumes[i];
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.MinXDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.MinYDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.MaxXDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.MaxYDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.CornerRadiusDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.ThicknessDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.NearDepthDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.FarDepthDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.SigmaPerDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.Ior));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.Tint.LinearR));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.Tint.LinearG));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(volume.Tint.LinearB));
            Mix(ref hash, (uint)volume.OrderedRank);
            Mix(ref hash, (uint)volume.VolumeId);
            Mix(ref hash, (uint)volume.FaceId);
            Mix(ref hash, (uint)volume.Policy);
        }

        // 保护集进签名：继承卡出现/消失/移动都必须推进代次，否则求值端会拿上一代的保护矩形。
        Mix(ref hash, (uint)protectedRegions.Length);
        for (var i = 0; i < protectedRegions.Length; i++)
        {
            var region = protectedRegions[i];
            Mix(ref hash, BitConverter.SingleToUInt32Bits(region.MinXDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(region.MinYDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(region.MaxXDip));
            Mix(ref hash, BitConverter.SingleToUInt32Bits(region.MaxYDip));
            var subject = region.Subject ?? string.Empty;
            Mix(ref hash, (uint)subject.Length);
            for (var c = 0; c < subject.Length; c++) Mix(ref hash, subject[c]);
        }

        return hash;
    }

    /// <summary>保护集 → 不可变数组（统一在这里拷一次；空/未传 ⇒ 共享空数组，读取侧不分配）。</summary>
    private static SurfaceVolumeProtectedRegion[] CopyProtected(
        IReadOnlyList<SurfaceVolumeProtectedRegion>? regions)
    {
        if (regions is null || regions.Count == 0) return Array.Empty<SurfaceVolumeProtectedRegion>();

        var copy = new SurfaceVolumeProtectedRegion[regions.Count];
        for (var i = 0; i < copy.Length; i++) copy[i] = regions[i];
        return copy;
    }

    private static void Mix(ref ulong hash, uint value)
    {
        hash ^= value;
        hash *= FnvPrime;
    }

    /// <summary>一次发布后的不可变快照（代次 / 签名 / 表 / 参数 / 保护集同一次可见）。</summary>
    private sealed record Snapshot(
        long Generation,
        ulong Signature,
        SurfaceVolumeTable? Table,
        SurfaceEvalParameters Parameters,
        SurfaceVolumeProtectedRegion[] Protected);
}
