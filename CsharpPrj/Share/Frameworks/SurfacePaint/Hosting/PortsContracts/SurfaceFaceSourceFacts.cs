#nullable enable

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 本拍卡面的**像素来源事实**（引擎 / CPU 回退 / 帧内短路 / 无面）。
/// <para>存在的理由：引擎尺寸槽配额（同尺寸 2 次/1000ms）会让命中卡在「引擎帧」与「CPU 回退帧」之间交替，
/// 两条路径像素不同源（引擎有体积/厚度，CPU 没有）。只看帧级 <c>backend</c> 无法判定这种交替
/// （帧 backend 仍是 engine，个别卡却已回退 CPU）；必须逐拍给出四个计数。</para>
/// <para>口径：分母 = 本帧真正产面的卡（继承卡不产面、不参与）；<see cref="EngineFaces"/> +
/// <see cref="CpuFallbackFaces"/> + <see cref="MissingFaces"/> 等于该分母。</para>
/// </summary>
/// <param name="EngineFaces">由主后端（引擎）直接产面的卡数。</param>
/// <param name="CpuFallbackFaces">引擎未给面、本帧内由 CPU 重画成功的卡数（含尺寸槽拒绝/回读未就绪）。</param>
/// <param name="ShortCircuitedFaces">因帧内短路（连续未就绪）而未再尝试引擎、直接走 CPU 的卡数。</param>
/// <param name="MissingFaces">CPU 回退也失败、本帧留空面的卡数。</param>
public readonly record struct SurfaceFaceSourceFacts(
    int EngineFaces,
    int CpuFallbackFaces,
    int ShortCircuitedFaces,
    int MissingFaces)
{
    /// <summary>空事实（尚未完整合成过 / 跳过拍沿用上一帧时为默认值）。</summary>
    public static readonly SurfaceFaceSourceFacts Empty = default;

    /// <summary>
    /// 本拍缺面的**环节分布**（逐卡 <see cref="SurfaceCardFace.Absence"/> 的聚合）。
    /// <para>与 <see cref="MissingFaces"/> 同源同拍：五类之和必须等于缺面卡数；
    /// 逐卡明细在快照 <c>Cards</c> 里，日志行 <c>surface.face.absence</c> 与其一一对应。</para>
    /// </summary>
    public SurfaceFaceAbsenceCounts Absence { get; init; } = SurfaceFaceAbsenceCounts.Empty;

    /// <summary>
    /// 缺面集合签名（卡键 + 环节，顺序无关）。恢复预算据此判定「缺面集合是否变化」：
    /// 变化 = 有新的结算信息，值得再补踢；连续同签名 ⇒ 有界停止。
    /// </summary>
    public long MissingSignature { get; init; }


    /// <summary>本帧真正产面的卡数（<see cref="EngineFaces"/> + <see cref="CpuFallbackFaces"/> + <see cref="MissingFaces"/>）。</summary>
    public int RenderableFaces => EngineFaces + CpuFallbackFaces + MissingFaces;

    /// <summary>
    /// 本拍像素来源的单一判定：<c>none</c>（无产面卡）/ <c>engine</c>（全部引擎）/
    /// <c>cpu</c>（全部 CPU 路径）/ <c>mixed</c>（两条路径同帧并存 = 双源交替）。
    /// </summary>
    public string Source
        => RenderableFaces <= 0
            ? "none"
            : CpuFallbackFaces == 0 && MissingFaces == 0
                ? "engine"
                : EngineFaces == 0
                    ? "cpu"
                    : "mixed";
}
