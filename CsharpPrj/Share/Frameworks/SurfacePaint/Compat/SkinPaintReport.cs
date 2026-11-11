#nullable enable

using System;
using System.Collections.Generic;
using Share.SurfacePaint;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;

namespace Share.SurfacePaint.Compat;

/// <summary>单层绘制结果（K6 兼容取值域；语义真源 = <see cref="SurfacePaintOutcome"/>，两者按名一一对应）。</summary>
public enum PaintOutcome
{
    /// <summary>按声明完整落笔。</summary>
    Ok,

    /// <summary>降级落笔（如 backdrop 无快照 ⇒ 近似），像素有输出但语义不完整。</summary>
    Degraded,

    /// <summary>未落笔（声明非法/资源缺失/未实现）；必须有明细原因。</summary>
    Skipped,

    /// <summary>落笔抛异常；单层失败不中断其他层，但报告必须可见。</summary>
    Failed,
}

/// <summary>
/// 一帧绘制报告（**纯投影**）：判定真源 = <see cref="SurfacePaintReport"/>。
/// <para>本类型不再持有任何判定逻辑：<see cref="Painted"/> / <see cref="PaintedLayers"/> /
/// <see cref="Outcome"/> 的语义全部委托框架报告，<see cref="From"/> 是唯一投影入口。</para>
/// <para>为什么保留而不删除：它是已发布的兼容 API（PublicApi 基线），同时被
/// <c>SkinPaintEngine.PaintReport</c> 与本层测试消费；删除需要跨层改载体返回类型并重建基线，
/// 而「委托 + 单一转换入口」已经消除了重复判定，风险与收益不匹配。收尾时可整类删除。</para>
/// </summary>
/// <param name="Total">参与本帧的层数。</param>
/// <param name="Ok">完整落笔层数。</param>
/// <param name="Degraded">降级落笔层数。</param>
/// <param name="Skipped">跳过层数。</param>
/// <param name="Failed">异常层数。</param>
/// <param name="Details">兼容文本明细（由结构化明细在边界投影而来）。</param>
public sealed record SkinPaintReport(
    int Total, int Ok, int Degraded, int Skipped, int Failed, IReadOnlyList<string> Details)
{
    /// <summary>空报告（未挂载/无层）。</summary>
    public static readonly SkinPaintReport Empty = From(SurfacePaintReport.Empty);

    /// <summary>框架报告 → 兼容报告（**唯一正向投影入口**）。</summary>
    /// <param name="report">框架报告。</param>
    public static SkinPaintReport From(SurfacePaintReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new SkinPaintReport(
            report.Total,
            report.Ok,
            report.Degraded,
            report.Skipped,
            report.Failed,
            report.Details.Count == 0 ? Array.Empty<string>() : report.Details.ToLegacyLines());
    }

    /// <summary>计数语义的委托载体（明细不参与这三项判定，传空清单避免无谓的文本反解析）。</summary>
    private SurfacePaintReport Counts => new(Total, Ok, Degraded, Skipped, Failed, SurfaceDegradationSet.Empty);

    /// <summary>至少一层完整落笔（降级只算有像素，不算画对）。</summary>
    public bool Painted => Counts.Painted;

    /// <summary>实际落笔层数（完整 + 降级）。</summary>
    public int PaintedLayers => Counts.PaintedLayers;

    /// <summary>整帧结论（判定委托框架；本层只做枚举名映射）。</summary>
    public PaintOutcome Outcome => Counts.Outcome switch
    {
        SurfacePaintOutcome.Ok => PaintOutcome.Ok,
        SurfacePaintOutcome.Degraded => PaintOutcome.Degraded,
        SurfacePaintOutcome.Skipped => PaintOutcome.Skipped,
        _ => PaintOutcome.Failed,
    };

    /// <summary>
    /// 合并两段绘制：层数交由框架 <see cref="SurfacePaintReport.Merge"/> 求和；
    /// 明细按框架的同一拼接规则（非空侧优先，两侧都非空则串联）保留文本形态。
    /// </summary>
    /// <param name="other">另一段报告（可空）。</param>
    public SkinPaintReport Merge(SkinPaintReport? other)
    {
        if (other is null) return this;

        var counts = Counts.Merge(other.Counts);
        return new SkinPaintReport(
            counts.Total, counts.Ok, counts.Degraded, counts.Skipped, counts.Failed,
            Details.Count == 0 ? other.Details
            : other.Details.Count == 0 ? Details
            : Concat(Details, other.Details));
    }

    /// <summary>单层异常：记 Failed 且原因可见（原文进降级 Detail，不另造码）。</summary>
    /// <param name="primitive">图元/层名。</param>
    /// <param name="detail">失败原因。</param>
    public static SkinPaintReport FailedLayer(string primitive, string detail)
        => From(new SurfacePaintReport(
            1, 0, 0, 0, 1,
            SurfaceDegradationSet.From(new[]
            {
                SurfaceDegradation.Create(
                    SurfaceReason.Unspecified,
                    SurfaceDegradationStage.Unknown,
                    SurfaceDegradationScope.Layer,
                    detail: "failed:" + primitive + ":" + detail),
            })));

    /// <summary>单行证据。</summary>
    public string Describe()
        => string.Format("total={0} ok={1} degraded={2} skipped={3} failed={4} details={5}",
            Total, Ok, Degraded, Skipped, Failed,
            Details.Count == 0 ? "-" : string.Join(";", Details));

    private static string[] Concat(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var merged = new string[left.Count + right.Count];
        for (var i = 0; i < left.Count; i++) merged[i] = left[i];
        for (var i = 0; i < right.Count; i++) merged[left.Count + i] = right[i];
        return merged;
    }
}
