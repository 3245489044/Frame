using System;

namespace Share.SurfaceVolume.Model;

/// <summary>一个体积在某像素上的有效纵深跨度（DIP）：起点 = 近端，终点 = 近端 + min(程长, 该点板厚)。</summary>
public readonly record struct SurfaceVolumeSpan
{
    /// <summary>表内体积下标（全局 z 序数组的下标）。</summary>
    public int VolumeIndex { get; init; }

    /// <summary>该体积的声明序秩（仅并列裁决用）。</summary>
    public int OrderedRank { get; init; }

    public float StartDepthDip { get; init; }

    public float EndDepthDip { get; init; }

    public float SigmaPerDip { get; init; }

    public float LengthDip => EndDepthDip - StartDepthDip;
}

/// <summary>切点法的单段结果：段内消光 = 成员 Σσᵢ；<see cref="MemberCount"/> &gt; 1 即共程段。</summary>
public readonly record struct SurfaceVolumeSegment
{
    public float StartDepthDip { get; init; }

    public float EndDepthDip { get; init; }

    public float SigmaPerDip { get; init; }

    public int MemberCount { get; init; }

    public float LengthDip => EndDepthDip - StartDepthDip;

    public bool IsShared => MemberCount > 1;
}

/// <summary>
/// 可见性归属（唯一实现）：序 / 贡献 / 共程段。
/// <para><b>覆盖不在此处</b>：覆盖（含恒等元、不扣圆角）见 <see cref="SurfaceVolumeCoverage"/>。
/// 贡献者 = 覆盖 ∧ 非恒等元（厚度&gt;0 ∧ σ&gt;0）∧ 该点板厚&gt;0；恒等元只出现在覆盖候选里，
/// 不产段、不衰减（否则会伪造共程）。</para>
/// <para>序 = <see cref="SurfaceVolume.NearDepthDip"/> 升序 → <c>round(z/q)</c> → <see cref="SurfaceVolume.OrderedRank"/>；
/// Assembly 与 Eval 都须调此处，不得自带第二套比较逻辑。</para>
/// <para>纯函数、无状态、无 IO、无分配。颜色不在此层混合：段内染色权重口径尚未裁决
/// （均分 vs Σσᵢcᵢ/Σσᵢ），本层只给 <see cref="SurfaceVolumeSegment.SigmaPerDip"/> 与
/// <see cref="SurfaceVolumeSegment.MemberCount"/>。</para>
/// </summary>
public static class SurfaceVolumeVisibility
{
    /// <summary>段长下限（DIP）：短于此视为零长（浮点重复断点），与内核同口径。</summary>
    public const float MinSegmentDip = 1e-5f;

    /// <summary>
    /// 参与合成判定：覆盖 ∧ 非恒等元 ∧ <c>ThicknessAt&gt;0</c>。
    /// 板厚取自注入端口（公式真源在内核），本层不重算。覆盖候选（含恒等元）请用
    /// <see cref="SurfaceVolumeCoverage.IsCovered"/>。
    /// </summary>
    public static bool IsContributor(
        in SurfaceVolume volume, float xDip, float yDip, ISurfaceVolumeFieldPort field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return SurfaceVolumeCoverage.IsCovered(volume, xDip, yDip)
            && !volume.IsIdentity
            && field.ThicknessAtDip(volume, xDip, yDip) > 0f;
    }

    /// <summary>
    /// 序：<see cref="SurfaceVolume.NearDepthDip"/> 升序 → <c>round(z/q)</c> → <see cref="SurfaceVolume.OrderedRank"/>
    /// → <see cref="SurfaceVolume.FaceId"/> 四段字典序。
    /// <para>第四段不可省：<see cref="SurfaceVolume.OrderedRank"/> 是<b>卡内层秩</b>，换卡从 0 重来，
    /// 仅三段无法区分「不同卡 + 同层号 + 同近端深度」，那会让全序退化为静默错值。</para>
    /// </summary>
    /// <param name="depthQuantumDip">深度量化档 q（DIP，须为正）：只参与并列裁决，不改主序。</param>
    public static int CompareOrder(in SurfaceVolume left, in SurfaceVolume right, float depthQuantumDip)
    {
        if (!(depthQuantumDip > 0f) || !float.IsFinite(depthQuantumDip))
            throw new ArgumentOutOfRangeException(nameof(depthQuantumDip), $"深度量化档必须为有限正数（{depthQuantumDip}）");

        var byDepth = left.NearDepthDip.CompareTo(right.NearDepthDip);
        if (byDepth != 0) return byDepth;

        var byQuantum = QuantizeDepthKey(left.NearDepthDip, depthQuantumDip)
            .CompareTo(QuantizeDepthKey(right.NearDepthDip, depthQuantumDip));
        if (byQuantum != 0) return byQuantum;

        var byRank = left.OrderedRank.CompareTo(right.OrderedRank);
        if (byRank != 0) return byRank;

        return left.FaceId.CompareTo(right.FaceId);
    }

    /// <summary>深度量化键 <c>round(z/q)</c>（无量纲整数档）。</summary>
    public static long QuantizeDepthKey(float depthDip, float depthQuantumDip)
        => (long)MathF.Round(depthDip / depthQuantumDip);

    /// <summary>
    /// 单体积的有效跨度：非贡献者 / 有效厚度≈0 ⇒ false（不进段表，避免伪造共程）。
    /// </summary>
    public static bool TryResolveSpan(
        int volumeIndex,
        in SurfaceVolume volume,
        float xDip,
        float yDip,
        ISurfaceVolumeFieldPort field,
        out SurfaceVolumeSpan span)
    {
        span = default;
        if (!IsContributor(volume, xDip, yDip, field)) return false;

        var local = MathF.Min(volume.PathLengthDip, field.ThicknessAtDip(volume, xDip, yDip));
        if (local <= MinSegmentDip) return false;

        span = new SurfaceVolumeSpan
        {
            VolumeIndex = volumeIndex,
            OrderedRank = volume.OrderedRank,
            StartDepthDip = volume.NearDepthDip,
            EndDepthDip = volume.NearDepthDip + local,
            SigmaPerDip = volume.SigmaPerDip,
        };
        return true;
    }

    /// <summary>
    /// 切点法分段：所有跨度端点去重排序，逐段求成员集；段内 <c>σ = Σσᵢ</c>。
    /// <para>输入须按 <see cref="CompareOrder"/> 升序（表内候选天然是全局 z 序子序列）；
    /// 输出按深度升序，无成员的空隙不产出段。</para>
    /// </summary>
    /// <param name="destination">容量须 ≥ <c>2 × spans.Length</c>（段数上界 2n−1），不足即抛，禁静默截断。</param>
    /// <returns>写入的段数。</returns>
    public static int BuildSegments(ReadOnlySpan<SurfaceVolumeSpan> spans, Span<SurfaceVolumeSegment> destination)
    {
        if (spans.Length == 0) return 0;

        var capacity = spans.Length * 2;
        if (destination.Length < capacity)
            throw new ArgumentException(
                $"destination 容量 {destination.Length} 不足以容纳分段（需要 ≥{capacity}）", nameof(destination));

        var cursor = float.PositiveInfinity;
        for (var i = 0; i < spans.Length; i++)
            cursor = MathF.Min(cursor, spans[i].StartDepthDip);
        if (!float.IsFinite(cursor)) return 0;

        var count = 0;
        while (true)
        {
            var next = float.PositiveInfinity;
            for (var i = 0; i < spans.Length; i++)
            {
                var span = spans[i];
                if (span.StartDepthDip > cursor + MinSegmentDip)
                    next = MathF.Min(next, span.StartDepthDip);
                if (span.EndDepthDip > cursor + MinSegmentDip)
                    next = MathF.Min(next, span.EndDepthDip);
            }

            if (!float.IsFinite(next)) break;

            var mid = cursor + (next - cursor) * 0.5f;
            var sigma = 0f;
            var members = 0;
            for (var i = 0; i < spans.Length; i++)
            {
                var span = spans[i];
                if (mid < span.StartDepthDip || mid >= span.EndDepthDip) continue;
                sigma += span.SigmaPerDip;
                members++;
            }

            if (members > 0)
            {
                destination[count++] = new SurfaceVolumeSegment
                {
                    StartDepthDip = cursor,
                    EndDepthDip = next,
                    SigmaPerDip = sigma,
                    MemberCount = members,
                };
            }

            cursor = next;
        }

        return count;
    }
}
