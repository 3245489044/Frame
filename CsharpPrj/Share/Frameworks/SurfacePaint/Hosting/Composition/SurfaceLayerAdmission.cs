#nullable enable

using SurfacePaint.Contracts;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 分层准入结论（**策略**）：只回答「本帧要不要建累加器」与「供给失败该记哪条降级」，不建任何资源。
/// <para>与资源创建分开的原因：旧实现把需求轴、供给轴、滞回闸、建场、异常兜底写在同一个方法里，
/// 于是「为什么本帧没分层」只能靠读分支顺序还原。</para>
/// </summary>
/// <param name="Build">是否允许创建累加器。</param>
/// <param name="DegradationCode">本帧需要记录的供给/降级原因（null ⇒ 无事）。</param>
/// <param name="DegradationDetail">降级明细（两轴描述，供复算）。</param>
internal readonly record struct SurfaceLayerAdmission(
    bool Build,
    SurfaceReason? DegradationCode,
    string? DegradationDetail);

/// <summary>
/// 分层需求/供给策略（**唯一实现**）：需求轴与供给轴各自判定、各自留痕，任何轴判不了都不猜。
/// <list type="number">
/// <item>需求轴：档位放行（<c>EmitsBackdrop</c>）∧ 载体为整窗合成后端。</item>
/// <item>供给轴：无条件下先读，可用 / 进行中 / 未请求 / 不可用四态；被扣留就记账，与本帧是否需要无关
/// （否则根因会被自身后果遮蔽）。</item>
/// <item>闸门：滞回关闭 / <see cref="SurfaceLayerComposite.Enabled"/> 只决定「本帧要不要建累加器」，
/// 不进需求判据（关闭时本帧仍可能需要背板像素，走窗口级背景）。</item>
/// </list>
/// </summary>
internal static class SurfaceLayerAdmissionRules
{
    /// <summary>求本帧分层准入（唯一实现）。</summary>
    /// <param name="spec">本帧分层规格（null ⇒ 无声明组，不建、不记账）。</param>
    /// <param name="backendKind">本帧后端。</param>
    /// <param name="backdrop">窗口级背板供给。</param>
    /// <param name="layeredAdmitted">滞回闸结论（false ⇒ 冷却中，本帧不建）。</param>
    /// <param name="compositeEnabled">累积器总开关。</param>
    public static SurfaceLayerAdmission Evaluate(
        SurfaceGlassSpec? spec,
        SurfaceBackendKind backendKind,
        SurfaceTextureFrame? backdrop,
        bool layeredAdmitted,
        bool compositeEnabled)
    {
        // 无声明组（没有任何槽声明要背板）⇒ 不建累加器；这不是降级，无需记账。
        if (spec is null) return new SurfaceLayerAdmission(false, null, null);

        var demand = SurfaceBackdropDemandRules.Of(spec, backendKind);
        var provision = SurfaceBackdropProvision.Evaluate(backdrop, demand);

        SurfaceReason? code = null;
        string? detail = null;
        // 记账口径：进行中/不可用无条件记（正是会被自身后果遮蔽的根因）；
        // 「未请求」只在**本帧需要背板**时记（不需要 + 未请求 = 非玻璃窗口的常态，属静态属性）。
        if (provision.Withheld && (provision.Needed || provision.State != SurfaceSourceState.NotRequested))
        {
            var degraded = provision.State == SurfaceSourceState.Unavailable
                           && spec.OpticsDegrades.Count > 0;
            code = provision.State switch
            {
                SurfaceSourceState.InProgress => SurfaceReason.BackdropPending,
                SurfaceSourceState.NotRequested => SurfaceReason.BackdropNotRequested,
                _ => degraded ? SurfaceReason.LayeredBackdropDegraded : SurfaceReason.LayeredBackdropAbsent,
            };
            detail = provision.Describe();
        }

        var build = layeredAdmitted
                    && compositeEnabled
                    && provision.Admits
                    && backdrop is not null;
        return new SurfaceLayerAdmission(build, code, detail);
    }
}
