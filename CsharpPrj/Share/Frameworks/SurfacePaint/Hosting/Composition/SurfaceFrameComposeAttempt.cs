#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;

namespace Share.SurfacePaint.Hosting;

/// <summary>一次合成尝试的终态（**唯一帧级失败出口**）。</summary>
internal enum SurfaceFrameComposeStatus
{
    /// <summary>产出了成品帧（可能含缺面/降级，但仍是可交付的帧）。</summary>
    Completed = 0,

    /// <summary>非玻璃的帧级失败（装配错误 / 光学提交失败 / 设备级失败）：本拍无成品。</summary>
    Aborted = 1,

    /// <summary>部分交付：有卡失败（缺面/异常）但仍有可交付成品（M4：micro 失败不升级为 macro 失败）。</summary>
    Partial = 2,
}

/// <summary>
/// 一次合成尝试的结果。
/// <para>三条出口：<see cref="Completed"/>（干净成品）、<see cref="Partial"/>（有卡失败但仍有成品）、
/// <see cref="Aborted"/>（设备/宿主级失败，无成品）。**单卡异常不是中止**：两条通道
/// （单卡 / 批量）都落 <see cref="Partial"/>，由 <c>SurfaceFrameCardFailure</c> 逐卡登记失败事实。</para>
/// <para><see cref="GlassSlotDisabled"/> = 本拍被逐槽禁用的玻璃卡数（该槽就地降为
/// <see cref="SurfaceGlassSpec.WithoutBackdrop"/> 形态并记账；**不**作废已产出的像素）。</para>
/// </summary>
internal sealed class SurfaceFrameComposeAttempt
{
    private SurfaceFrameComposeAttempt(
        SurfaceFrameComposeStatus status,
        SurfaceFrameSnapshot snapshot,
        string reason,
        int glassSlotDisabled,
        IReadOnlyDictionary<string, SurfaceCardFace> faces,
        Bitmap? pageField,
        List<SurfaceDegradation> degradations,
        SurfaceFrameAbortCause? abortCause = null)
    {
        Status = status;
        Snapshot = snapshot;
        Reason = reason;
        GlassSlotDisabled = glassSlotDisabled;
        Faces = faces;
        PageField = pageField;
        Degradations = degradations;
        AbortCause = abortCause;
    }

    /// <summary>本拍终态。</summary>
    public SurfaceFrameComposeStatus Status { get; }

    /// <summary>中止原因（仅 <see cref="SurfaceFrameComposeStatus.Aborted"/> 非空；封闭枚举）。</summary>
    public SurfaceFrameAbortCause? AbortCause { get; }

    /// <summary>成品快照（<see cref="SurfaceFrameComposeStatus.Aborted"/> 时无意义）。</summary>
    public SurfaceFrameSnapshot Snapshot { get; }

    /// <summary>失败原因（Completed ⇒ 空串）。</summary>
    public string Reason { get; }

    /// <summary>本拍被逐槽禁用的玻璃卡数。</summary>
    public int GlassSlotDisabled { get; }

    /// <summary>本拍卡面（失败时用于释放自有像素）。</summary>
    public IReadOnlyDictionary<string, SurfaceCardFace> Faces { get; }

    /// <summary>本拍页场（失败时用于释放）。</summary>
    public Bitmap? PageField { get; }

    /// <summary>本拍降级清单（诊断用）。</summary>
    public List<SurfaceDegradation> Degradations { get; }

    /// <summary>成品帧。</summary>
    public static SurfaceFrameComposeAttempt Completed(
        SurfaceFrameSnapshot snapshot, int glassSlotDisabled,
        IReadOnlyDictionary<string, SurfaceCardFace> faces, Bitmap? pageField,
        List<SurfaceDegradation> degradations)
        => new(SurfaceFrameComposeStatus.Completed, snapshot, string.Empty, glassSlotDisabled,
            faces, pageField, degradations);

    /// <summary>部分交付帧（有成品；失败卡缺面，原因必须可见）。</summary>
    public static SurfaceFrameComposeAttempt Partial(
        string reason, SurfaceFrameSnapshot snapshot, int glassSlotDisabled,
        IReadOnlyDictionary<string, SurfaceCardFace> faces, Bitmap? pageField,
        List<SurfaceDegradation> degradations)
        => new(SurfaceFrameComposeStatus.Partial, snapshot, reason, glassSlotDisabled,
            faces, pageField, degradations);

    /// <summary>
    /// 中止帧（无成品；调用方必须释放自有像素）。
    /// <para>实参是**封闭枚举**而不是自由文本：字符串实参会让「单卡失败」重新混进中止档
    /// （门禁按 <c>SurfaceFrameAbortCause</c> 判定，见 <c>Check-FrameDisposition</c>）。</para>
    /// </summary>
    /// <param name="cause">中止原因（设备/宿主级）。</param>
    /// <param name="detail">附加事实（可为空；不参与档位判定）。</param>
    public static SurfaceFrameComposeAttempt Aborted(
        SurfaceFrameAbortCause cause, string detail, int glassSlotDisabled,
        IReadOnlyDictionary<string, SurfaceCardFace> faces, Bitmap? pageField,
        List<SurfaceDegradation> degradations)
    {
        var code = SurfaceFrameAbortReason.Code(cause);
        var reason = string.IsNullOrEmpty(detail) ? code : code + ":" + detail;
        return new(SurfaceFrameComposeStatus.Aborted, SurfaceFrameSnapshot.Empty, reason, glassSlotDisabled,
            faces, pageField, degradations, cause);
    }

    /// <summary>丢弃未成品的自有像素（CPU 面 + 页场）。引擎面是借用的，不释放。</summary>
    public void ReleaseUncommitted()
    {
        foreach (var face in Faces.Values) face.Release();
        PageField?.Dispose();
    }
}
