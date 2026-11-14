#nullable enable

using System;
using System.Collections.Generic;
using UiBackend;

namespace Share.SurfacePaint;

/// <summary>单层绘制结果（失败/降级语义唯一枚举）。</summary>
public enum SurfacePaintOutcome
{
    /// <summary>按声明完整落笔。</summary>
    Ok,

    /// <summary>降级落笔（如 backdrop 无快照 ⇒ 近似）。</summary>
    Degraded,

    /// <summary>未落笔（声明非法/资源缺失/未实现）。</summary>
    Skipped,

    /// <summary>落笔抛异常；单层失败不中断其他层。</summary>
    Failed,
}

/// <summary>绘制范围：全部 / 仅静态 / 仅动态（Sheen）。</summary>
public enum SurfacePaintScope
{
    /// <summary>全部相位（含高光）。</summary>
    All,

    /// <summary>静态相位（Underlay/Fill/Edge/Overlay）。</summary>
    Static,

    /// <summary>仅动态相位（Sheen）。</summary>
    Dynamic,
}

/// <summary>一帧绘制报告（载体无关；宿主可映射到自己的报告类型）。</summary>
/// <param name="Total">参与本帧的层数（按相位过滤后）。</param>
/// <param name="Ok">完整落笔层数。</param>
/// <param name="Degraded">降级落笔层数。</param>
/// <param name="Skipped">跳过层数。</param>
/// <param name="Failed">异常层数。</param>
/// <param name="Details">
/// 明细（结构化：码 + 主体 + 细节）。日志/断言读结构字段，
/// 精确码用 <see cref="SurfaceDegradationSet.ContainsCode"/>，同类粗判用 <see cref="SurfaceDegradationSet.ContainsKind"/>。
/// </param>
public sealed record SurfacePaintReport(
    int Total, int Ok, int Degraded, int Skipped, int Failed, SurfaceDegradationSet Details)
{
    /// <summary>空报告（未挂载/无层）。</summary>
    public static readonly SurfacePaintReport Empty = new(0, 0, 0, 0, 0, SurfaceDegradationSet.Empty);

    /// <summary>
    /// 本帧玻璃光学项的降级键清单（结构化；内容为空/平坦时被摘的 Blur/Refract/Dispersion）。
    /// <para>与层行 <c>backdrop:emulated</c> **同属这一份报告**：前者回答「怎么画的」，本属性回答「为什么」，
    /// 两件事实分开存、不拼成字符串。空 = 无降级。</para>
    /// </summary>
    public IReadOnlyList<SurfaceGlassOpticsDegrade> GlassDegradations { get; init; } =
        Array.Empty<SurfaceGlassOpticsDegrade>();

    /// <summary>
    /// 本帧**跳过层**的身份（<c>图元:角色</c>，按落笔顺序；不含 failed / degraded / unresolved-value）。
    /// <para>与 <see cref="Skipped"/> 计数同源：该计数是长度判据，本清单是逐项身份。
    /// 消费者要「跳过了什么」时读这里，**不得**用 <see cref="Details"/> 全量投影顶替。</para>
    /// </summary>
    public IReadOnlyList<string> SkippedLayers { get; init; } = Array.Empty<string>();

    /// <summary>至少一层完整落笔（降级只算有像素，不算画对）。</summary>
    public bool Painted => Ok > 0;

    /// <summary>实际落笔层数（完整 + 降级）。</summary>
    public int PaintedLayers => Ok + Degraded;

    /// <summary>整帧结论：Failed &gt; Degraded &gt; Ok &gt; Skipped。</summary>
    public SurfacePaintOutcome Outcome =>
        Failed > 0 ? SurfacePaintOutcome.Failed
        : Degraded > 0 ? SurfacePaintOutcome.Degraded
        : Ok > 0 ? SurfacePaintOutcome.Ok
        : SurfacePaintOutcome.Skipped;

    /// <summary>
    /// 【待删】旧字符串形态明细投影（逐项与结构体化之前的 <c>IReadOnlyList&lt;string&gt;</c> 一致），仅供未改完的消费者过渡。
    /// <para>删除条件：全部消费者改为读 <see cref="Details"/> 的结构字段（含 <c>SkinDiagnostics.LastSkipped</c>、
    /// <c>SkinPaintEngine.Paint/PaintDynamic</c>）后，本属性与 <see cref="SurfaceDegradationSet.ToLegacyLines"/> 一并删除。</para>
    /// <para>禁止用于日志载荷：日志要 kind/subject 时直接投影结构体。</para>
    /// </summary>
    [Obsolete("待删：消费者全部改读 Details 结构字段后删除（过渡期内禁止用于日志载荷）。")]
    public IReadOnlyList<string> DetailLines => Details.ToLegacyLines();

    /// <summary>合并两段绘制（静态底图 + 动态层）：层数与明细相加（明细按结构字段去重）。</summary>
    public SurfacePaintReport Merge(SurfacePaintReport? other)
    {
        if (other is null) return this;
        return new SurfacePaintReport(
            Total + other.Total,
            Ok + other.Ok,
            Degraded + other.Degraded,
            Skipped + other.Skipped,
            Failed + other.Failed,
            Details.Merge(other.Details))
        {
            // 同一卡的两段绘制共用同一份选层结论：按记录等值去重，避免同一项记两次。
            GlassDegradations = UnionGlass(GlassDegradations, other.GlassDegradations),
            // 跳过层身份同样按并集（静态段 + 动态段各自只画自己的层，不会重复）。
            SkippedLayers = UnionSkipped(SkippedLayers, other.SkippedLayers),
        };
    }

    private static IReadOnlyList<string> UnionSkipped(
        IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (right.Count == 0) return left;
        if (left.Count == 0) return right;

        var merged = new List<string>(left);
        foreach (var item in right)
        {
            if (!merged.Contains(item)) merged.Add(item);
        }

        return merged;
    }

    private static IReadOnlyList<SurfaceGlassOpticsDegrade> UnionGlass(
        IReadOnlyList<SurfaceGlassOpticsDegrade> left, IReadOnlyList<SurfaceGlassOpticsDegrade> right)
    {
        if (right.Count == 0) return left;
        if (left.Count == 0) return right;

        var merged = new List<SurfaceGlassOpticsDegrade>(left);
        foreach (var item in right)
        {
            if (!merged.Contains(item)) merged.Add(item);
        }

        return merged;
    }

    /// <summary>单行证据。</summary>
    public string Describe()
        => string.Format("total={0} ok={1} degraded={2} skipped={3} failed={4} details={5}",
            Total, Ok, Degraded, Skipped, Failed,
            Details.Count == 0 ? "-" : Details.RenderItems());
}
