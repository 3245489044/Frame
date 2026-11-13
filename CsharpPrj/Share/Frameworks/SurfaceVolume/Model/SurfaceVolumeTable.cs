using System;
using System.Collections.Generic;

namespace Share.SurfaceVolume.Model;

/// <summary>
/// 屏幕空间体积表：<b>tile 16×16 DIP</b> 的求值索引 + tile 级 z 事件表。
/// 回答两件事：「某 DIP 点被哪些体积覆盖」与「按什么序」。
/// <para><b>tile 是求值遍历序的唯一空间划分</b>：tile 对齐屏幕 ⇒ 逐 tile 顺序扫描缓存友好。
/// chunk（32 cm）只作增量粒度，<b>禁</b>作遍历序（会把一次扫描变成随机跳格）。</para>
/// <para><b>全局 z 序一次</b>：体积按 <see cref="SurfaceVolumeVisibility.CompareOrder"/> 排序后固定下标，
/// tile 候选表是它的子序列 ⇒ 表内候选天然有序，逐像素无需再排。</para>
/// <para><b>覆盖与贡献分两层</b>：<see cref="CandidatesOfTile"/> 与 <see cref="CollectCoverageAt"/> 是几何覆盖
/// （含恒等元，D=0 档依赖它）；<see cref="CollectContributorsAt"/> 与 <see cref="CollectSpansAt"/> 才排除恒等元。</para>
/// <para>本类型只产数据；像素合成（Beer–Lambert/共程混合）由整屏求值器与穿透内核负责。</para>
/// </summary>
public sealed class SurfaceVolumeTable
{
    /// <summary>tile 边长（DIP）。</summary>
    public const int TileSizeDip = 16;

    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    private readonly SurfaceVolume[] _volumes;
    private readonly int[] _candidateOffsets;
    private readonly int[] _candidateItems;
    private readonly int[] _eventOffsets;
    private readonly SurfaceVolumeZEvent[] _events;
    private readonly int[] _tileDepth;
    private readonly bool[] _interiorTiles;
    private readonly int _tilesX;
    private readonly int _tilesY;
    private readonly int _viewportWidthDip;
    private readonly int _viewportHeightDip;
    private readonly float _depthQuantumDip;

    private SurfaceVolumeTable(
        SurfaceVolume[] volumes,
        int[] candidateOffsets,
        int[] candidateItems,
        int[] eventOffsets,
        SurfaceVolumeZEvent[] events,
        int[] tileDepth,
        bool[] interiorTiles,
        int tilesX,
        int tilesY,
        int viewportWidthDip,
        int viewportHeightDip,
        float depthQuantumDip)
    {
        _volumes = volumes;
        _candidateOffsets = candidateOffsets;
        _candidateItems = candidateItems;
        _eventOffsets = eventOffsets;
        _events = events;
        _tileDepth = tileDepth;
        _interiorTiles = interiorTiles;
        _tilesX = tilesX;
        _tilesY = tilesY;
        _viewportWidthDip = viewportWidthDip;
        _viewportHeightDip = viewportHeightDip;
        _depthQuantumDip = depthQuantumDip;
        Signature = ComputeSignature(volumes, tilesX, tilesY, viewportWidthDip, viewportHeightDip, depthQuantumDip);
    }

    /// <summary>
    /// 体积表（全局 z 序）。<see cref="SurfaceVolume.VolumeId"/> 已由本表盖章为该数组下标，
    /// 与 <see cref="SurfaceVolumeSpan.VolumeIndex"/> 同值。
    /// </summary>
    public ReadOnlySpan<SurfaceVolume> Volumes => _volumes;

    public int TilesX => _tilesX;

    public int TilesY => _tilesY;

    public int TileCount => _tilesX * _tilesY;

    public int ViewportWidthDip => _viewportWidthDip;

    public int ViewportHeightDip => _viewportHeightDip;

    /// <summary>深度量化档 q（DIP），只参与并列裁决。</summary>
    public float DepthQuantumDip => _depthQuantumDip;

    /// <summary>内容签名（体积全字段含卡身份/策略 ⊕ 视口 ⊕ 量化档）：表重建后变化即可判「索引已过期」。</summary>
    public long Signature { get; }

    /// <summary>
    /// 重建体积表与 tile 索引（卡集合/几何/声明变化时调用，非每帧）。
    /// </summary>
    /// <exception cref="ArgumentException">体积结构非法、序键重复（全局 z 序不唯一）。</exception>
    public static SurfaceVolumeTable Build(
        ReadOnlySpan<SurfaceVolume> volumes,
        int viewportWidthDip,
        int viewportHeightDip,
        float depthQuantumDip,
        ISurfaceVolumeFieldPort field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (viewportWidthDip <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportWidthDip), $"视口宽必须为正（{viewportWidthDip}）");
        if (viewportHeightDip <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportHeightDip), $"视口高必须为正（{viewportHeightDip}）");
        if (!(depthQuantumDip > 0f) || !float.IsFinite(depthQuantumDip))
            throw new ArgumentOutOfRangeException(nameof(depthQuantumDip), $"深度量化档必须为有限正数（{depthQuantumDip}）");

        var ordered = new SurfaceVolume[volumes.Length];
        volumes.CopyTo(ordered);
        for (var i = 0; i < ordered.Length; i++)
            ordered[i].Validate("SurfaceVolumeTable.Build");

        Array.Sort(ordered, new VolumeOrderComparer(depthQuantumDip));
        for (var i = 1; i < ordered.Length; i++)
        {
            // 重复判定用全序键（Near, round(z/q), OrderedRank, FaceId），与排序同一口径：仅 z 相同不构成重复。
            // 四段全同只剩两种来源：同一卡同一层重复产体积，或 FaceId 未赋号（跨卡退化成三段键）。
            if (SurfaceVolumeVisibility.CompareOrder(ordered[i - 1], ordered[i], depthQuantumDip) != 0) continue;

            throw new ArgumentException(
                $"体积四段序键全同（NearDepthDip={ordered[i].NearDepthDip}, OrderedRank={ordered[i].OrderedRank}, "
                + $"FaceId={ordered[i].FaceId}）：同一卡同一层重复产体积，或 FaceId 未赋号（须同代次内每卡唯一）",
                nameof(volumes));
        }

        // 盖章：排序后的下标即全局 VolumeId（输出而非输入，调用方不再自行排序/编号）。
        for (var i = 0; i < ordered.Length; i++)
            ordered[i] = ordered[i] with { VolumeId = i };

        var tilesX = (viewportWidthDip + TileSizeDip - 1) / TileSizeDip;
        var tilesY = (viewportHeightDip + TileSizeDip - 1) / TileSizeDip;
        var tileCount = tilesX * tilesY;

        var candidateOffsets = new int[tileCount + 1];
        var candidateItems = new List<int>(Math.Max(4, ordered.Length * 4));
        for (var tileIndex = 0; tileIndex < tileCount; tileIndex++)
        {
            candidateOffsets[tileIndex] = candidateItems.Count;
            var tx = tileIndex % tilesX;
            var ty = tileIndex / tilesX;
            var tileMinX = (float)(tx * TileSizeDip);
            var tileMinY = (float)(ty * TileSizeDip);
            var tileMaxX = Math.Min(tileMinX + TileSizeDip, viewportWidthDip);
            var tileMaxY = Math.Min(tileMinY + TileSizeDip, viewportHeightDip);

            for (var v = 0; v < ordered.Length; v++)
            {
                var volume = ordered[v];
                if (volume.MaxXDip <= tileMinX || volume.MinXDip >= tileMaxX) continue;
                if (volume.MaxYDip <= tileMinY || volume.MinYDip >= tileMaxY) continue;
                candidateItems.Add(v);
            }
        }

        candidateOffsets[tileCount] = candidateItems.Count;

        var candidateArray = candidateItems.ToArray();
        var tileDepth = new int[tileCount];
        for (var tileIndex = 0; tileIndex < tileCount; tileIndex++)
        {
            tileDepth[tileIndex] = MaxConcurrentDepth(
                ordered,
                candidateArray.AsSpan(candidateOffsets[tileIndex], candidateOffsets[tileIndex + 1] - candidateOffsets[tileIndex]));
        }

        var interiorTiles = new bool[tileCount];
        var eventOffsets = new int[tileCount + 1];
        var events = new List<SurfaceVolumeZEvent>(Math.Max(8, ordered.Length * 4));
        for (var tileIndex = 0; tileIndex < tileCount; tileIndex++)
        {
            eventOffsets[tileIndex] = events.Count;
            var start = candidateOffsets[tileIndex];
            var end = candidateOffsets[tileIndex + 1];
            if (start == end)
            {
                // 空 tile 的成员集恒定（空），同样走事件表快路径（零事件）。
                interiorTiles[tileIndex] = true;
                continue;
            }

            var tx = tileIndex % tilesX;
            var ty = tileIndex / tilesX;
            var tileMinX = (float)(tx * TileSizeDip);
            var tileMinY = (float)(ty * TileSizeDip);
            var tileMaxX = Math.Min(tileMinX + TileSizeDip, viewportWidthDip);
            var tileMaxY = Math.Min(tileMinY + TileSizeDip, viewportHeightDip);

            var interior = true;
            for (var c = start; c < end && interior; c++)
            {
                var volume = ordered[candidateItems[c]];
                // 恒等元不产段，不参与内区判定（它没有厚度场可依赖）。
                if (volume.IsIdentity) continue;
                interior = IsTileInterior(volume, tileMinX, tileMinY, tileMaxX, tileMaxY, field);
            }

            if (!interior) continue;

            interiorTiles[tileIndex] = true;
            var centerX = (tileMinX + tileMaxX) * 0.5f;
            var centerY = (tileMinY + tileMaxY) * 0.5f;
            var eventStart = events.Count;
            for (var c = start; c < end; c++)
            {
                var volumeIndex = candidateItems[c];
                var volume = ordered[volumeIndex];
                // 内区板厚恒定：切点可在 tile 级一次算好（边缘 tile 不出事件表，退回逐像素）。
                var local = MathF.Min(volume.PathLengthDip, field.ThicknessAtDip(volume, centerX, centerY));
                if (volume.SigmaPerDip <= 0f || local <= SurfaceVolumeVisibility.MinSegmentDip) continue;

                events.Add(new SurfaceVolumeZEvent(volume.NearDepthDip, volumeIndex, SurfaceVolumeZEventKind.Enter));
                events.Add(new SurfaceVolumeZEvent(volume.NearDepthDip + local, volumeIndex, SurfaceVolumeZEventKind.Exit));
            }

            events.Sort(eventStart, events.Count - eventStart, ZEventComparer.Instance);
        }

        eventOffsets[tileCount] = events.Count;

        return new SurfaceVolumeTable(
            ordered,
            candidateOffsets,
            candidateArray,
            eventOffsets,
            events.ToArray(),
            tileDepth,
            interiorTiles,
            tilesX,
            tilesY,
            viewportWidthDip,
            viewportHeightDip,
            depthQuantumDip);
    }

    /// <summary>屏幕点 → tile 下标（视口外 ⇒ false）。</summary>
    public bool TryTileIndexAt(float xDip, float yDip, out int tileIndex)
    {
        tileIndex = -1;
        if (!(xDip >= 0f) || !(yDip >= 0f)) return false;
        if (!(xDip < _viewportWidthDip) || !(yDip < _viewportHeightDip)) return false;

        var tx = (int)(xDip / TileSizeDip);
        var ty = (int)(yDip / TileSizeDip);
        tileIndex = ty * _tilesX + tx;
        return true;
    }

    /// <summary>tile 的候选体积下标（全局 z 序子序列）。</summary>
    public ReadOnlySpan<int> CandidatesOfTile(int tileIndex)
    {
        if ((uint)tileIndex >= (uint)TileCount)
            throw new ArgumentOutOfRangeException(nameof(tileIndex), $"tile 下标越界（{tileIndex}）");

        return _candidateItems.AsSpan(_candidateOffsets[tileIndex], _candidateOffsets[tileIndex + 1] - _candidateOffsets[tileIndex]);
    }

    /// <summary>
    /// 该 tile 候选的深度上界（同时覆盖同一深度的体积数）：半开区间 <c>[Near, Near+程长)</c>，
    /// <b>恒等元不计入</b>，<b>相邻贴合不算共程</b>（Far == 他者 Near 时不计）。
    /// <para>候选按外接矩形保守收取，故该值只可能偏大，不会把 D≥2 误判成 D=1。语义只依赖表，求值侧不得另算。</para>
    /// </summary>
    public int MaxConcurrentDepthOfTile(int tileIndex)
    {
        if ((uint)tileIndex >= (uint)TileCount)
            throw new ArgumentOutOfRangeException(nameof(tileIndex), $"tile 下标越界（{tileIndex}）");

        return _tileDepth[tileIndex];
    }

    /// <summary>该 tile 是否为内区（成员集与切点恒定，可走事件表快路径）。</summary>
    public bool IsInteriorTile(int tileIndex)
    {
        if ((uint)tileIndex >= (uint)TileCount)
            throw new ArgumentOutOfRangeException(nameof(tileIndex), $"tile 下标越界（{tileIndex}）");

        return _interiorTiles[tileIndex];
    }

    /// <summary>该 tile 的 z 事件表（深度升序）。边缘 tile 为空（须逐像素求）；空由 <see cref="IsInteriorTile"/> 区分。</summary>
    public ReadOnlySpan<SurfaceVolumeZEvent> EventsOfTile(int tileIndex)
    {
        if ((uint)tileIndex >= (uint)TileCount)
            throw new ArgumentOutOfRangeException(nameof(tileIndex), $"tile 下标越界（{tileIndex}）");

        return _events.AsSpan(_eventOffsets[tileIndex], _eventOffsets[tileIndex + 1] - _eventOffsets[tileIndex]);
    }

    /// <summary>
    /// <b>覆盖</b>：某 DIP 点被哪些体积几何覆盖（按全局 z 序输出）。<b>含恒等元</b>（零厚/σ=0 也返回），
    /// 不扣圆角 —— 这是 D=0 档「有卡即有候选」的依据。视口外 ⇒ 0。
    /// </summary>
    /// <param name="destination">容量须 ≥ tile 候选数，不足即抛（禁静默截断）。</param>
    public int CollectCoverageAt(float xDip, float yDip, Span<int> destination)
    {
        if (!TryTileIndexAt(xDip, yDip, out var tileIndex)) return 0;

        var candidates = CandidatesOfTile(tileIndex);
        if (destination.Length < candidates.Length)
            throw new ArgumentException(
                $"destination 容量 {destination.Length} 不足以容纳候选体积（{candidates.Length}）", nameof(destination));

        var count = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            var volumeIndex = candidates[i];
            if (SurfaceVolumeCoverage.IsCovered(_volumes[volumeIndex], xDip, yDip))
                destination[count++] = volumeIndex;
        }

        return count;
    }

    /// <summary>
    /// <b>贡献</b>：某 DIP 点参与合成的体积（按全局 z 序输出，已排除恒等元与圆角外缘）。
    /// 唯一实现在 <see cref="SurfaceVolumeVisibility.IsContributor"/>。视口外 ⇒ 0。
    /// </summary>
    /// <param name="destination">容量须 ≥ tile 候选数，不足即抛（禁静默截断）。</param>
    public int CollectContributorsAt(float xDip, float yDip, ISurfaceVolumeFieldPort field, Span<int> destination)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!TryTileIndexAt(xDip, yDip, out var tileIndex)) return 0;

        var candidates = CandidatesOfTile(tileIndex);
        if (destination.Length < candidates.Length)
            throw new ArgumentException(
                $"destination 容量 {destination.Length} 不足以容纳候选体积（{candidates.Length}）", nameof(destination));

        var count = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            var volumeIndex = candidates[i];
            if (SurfaceVolumeVisibility.IsContributor(_volumes[volumeIndex], xDip, yDip, field))
                destination[count++] = volumeIndex;
        }

        return count;
    }

    /// <summary>
    /// 某 DIP 点的有效跨度（按全局 z 序，已经是
    /// <see cref="SurfaceVolumeVisibility.BuildSegments"/> 的合法输入）。视口外 ⇒ 0。
    /// </summary>
    /// <param name="destination">容量须 ≥ tile 候选数，不足即抛（禁静默截断）。</param>
    public int CollectSpansAt(float xDip, float yDip, ISurfaceVolumeFieldPort field, Span<SurfaceVolumeSpan> destination)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!TryTileIndexAt(xDip, yDip, out var tileIndex)) return 0;

        var candidates = CandidatesOfTile(tileIndex);
        if (destination.Length < candidates.Length)
            throw new ArgumentException(
                $"destination 容量 {destination.Length} 不足以容纳候选体积（{candidates.Length}）", nameof(destination));

        var count = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            var volumeIndex = candidates[i];
            if (SurfaceVolumeVisibility.TryResolveSpan(volumeIndex, _volumes[volumeIndex], xDip, yDip, field, out var span))
                destination[count++] = span;
        }

        return count;
    }

    /// <summary>
    /// 内区 tile 的<b>贡献序</b>（Enter 事件序 = 全局 z 序，仅含贡献者）；非内区 ⇒ 抛
    /// （须逐像素走 <see cref="CollectContributorsAt"/>）。覆盖候选请用 <see cref="CandidatesOfTile"/>。
    /// </summary>
    /// <param name="destination">容量须 ≥ tile 候选数，不足即抛（禁静默截断）。</param>
    public int CollectContributorOrderOfTile(int tileIndex, Span<int> destination)
    {
        if (!IsInteriorTile(tileIndex))
            throw new InvalidOperationException($"tile {tileIndex} 非内区：序须逐像素求（CollectContributorsAt）");

        var candidates = CandidatesOfTile(tileIndex);
        if (destination.Length < candidates.Length)
            throw new ArgumentException(
                $"destination 容量 {destination.Length} 不足以容纳候选体积（{candidates.Length}）", nameof(destination));

        var events = EventsOfTile(tileIndex);
        var count = 0;
        for (var i = 0; i < events.Length; i++)
        {
            if (events[i].Kind != SurfaceVolumeZEventKind.Enter) continue;
            destination[count++] = events[i].VolumeIndex;
        }

        return count;
    }

    /// <summary>
    /// 深度上界计算：半开区间 [Near, Near+程长)，恒等元跳过，贴合（Far == Near）不计重叠。
    /// </summary>
    private static int MaxConcurrentDepth(SurfaceVolume[] volumes, ReadOnlySpan<int> candidates)
    {
        var max = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            var probe = volumes[candidates[i]];
            if (probe.IsIdentity) continue;

            var count = 0;
            for (var j = 0; j < candidates.Length; j++)
            {
                var other = volumes[candidates[j]];
                if (other.IsIdentity) continue;
                if (other.NearDepthDip <= probe.NearDepthDip
                    && probe.NearDepthDip < other.NearDepthDip + other.PathLengthDip) count++;
            }

            if (count > max) max = count;
        }

        return max;
    }

    /// <summary>
    /// 内区判定：可见 tile 矩形四角内距 ≥ 圆角半径 ⇒ 整块落在平板区。
    /// 依据 {u ≥ r} 是矩形向内腐蚀 r 的凸集（四角在内 ⇒ 整块在内），故四角检验既不漏也不误判。
    /// </summary>
    private static bool IsTileInterior(
        in SurfaceVolume volume, float minX, float minY, float maxX, float maxY, ISurfaceVolumeFieldPort field)
    {
        var radius = volume.CornerRadiusDip;
        return field.InsideDistanceDip(volume, minX, minY) >= radius
            && field.InsideDistanceDip(volume, maxX, minY) >= radius
            && field.InsideDistanceDip(volume, minX, maxY) >= radius
            && field.InsideDistanceDip(volume, maxX, maxY) >= radius;
    }

    private static long ComputeSignature(
        SurfaceVolume[] volumes, int tilesX, int tilesY, int widthDip, int heightDip, float depthQuantumDip)
    {
        var hash = FnvOffsetBasis;
        Mix(ref hash, tilesX);
        Mix(ref hash, tilesY);
        Mix(ref hash, widthDip);
        Mix(ref hash, heightDip);
        Mix(ref hash, depthQuantumDip);

        for (var i = 0; i < volumes.Length; i++)
        {
            var volume = volumes[i];
            Mix(ref hash, volume.MinXDip);
            Mix(ref hash, volume.MinYDip);
            Mix(ref hash, volume.MaxXDip);
            Mix(ref hash, volume.MaxYDip);
            Mix(ref hash, volume.CornerRadiusDip);
            Mix(ref hash, volume.ThicknessDip);
            Mix(ref hash, volume.NearDepthDip);
            Mix(ref hash, volume.FarDepthDip);
            Mix(ref hash, volume.SigmaPerDip);
            Mix(ref hash, volume.Ior);
            Mix(ref hash, volume.Tint.LinearR);
            Mix(ref hash, volume.Tint.LinearG);
            Mix(ref hash, volume.Tint.LinearB);
            Mix(ref hash, volume.OrderedRank);
            Mix(ref hash, volume.FaceId);
            Mix(ref hash, (int)volume.Policy);
        }

        return unchecked((long)hash);
    }

    private static void Mix(ref ulong hash, int value)
    {
        hash ^= (uint)value;
        hash *= FnvPrime;
    }

    private static void Mix(ref ulong hash, float value)
    {
        hash ^= BitConverter.SingleToUInt32Bits(value);
        hash *= FnvPrime;
    }

    private sealed class VolumeOrderComparer(float depthQuantumDip) : IComparer<SurfaceVolume>
    {
        public int Compare(SurfaceVolume x, SurfaceVolume y)
            => SurfaceVolumeVisibility.CompareOrder(x, y, depthQuantumDip);
    }

    private sealed class ZEventComparer : IComparer<SurfaceVolumeZEvent>
    {
        public static readonly ZEventComparer Instance = new();

        public int Compare(SurfaceVolumeZEvent x, SurfaceVolumeZEvent y)
        {
            var byDepth = x.DepthDip.CompareTo(y.DepthDip);
            if (byDepth != 0) return byDepth;

            var byKind = x.Kind.CompareTo(y.Kind);
            if (byKind != 0) return byKind;

            return x.VolumeIndex.CompareTo(y.VolumeIndex);
        }
    }
}
