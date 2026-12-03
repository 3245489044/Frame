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
/// <para>旧实现有两套帧级失败：光学提交返回 <c>Aborted</c>，卡异常与空计划直接 <c>throw</c>。
/// 抛出路径不释放已产出卡面（<c>DisposeUncommitted</c> 只覆盖 Aborted），且账本在尝试前已记 Composed。
/// 本类型把两条路径合并为「尝试 → 状态 → 边界出口」：卡异常也落到 <see cref="Aborted"/>，
/// 由入口统一释放并抛一次。</para>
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
        List<SurfaceDegradation> degradations)
    {
        Status = status;
        Snapshot = snapshot;
        Reason = reason;
        GlassSlotDisabled = glassSlotDisabled;
        Faces = faces;
        PageField = pageField;
        Degradations = degradations;
    }

    /// <summary>本拍终态。</summary>
    public SurfaceFrameComposeStatus Status { get; }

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

    /// <summary>失败帧（无成品；调用方必须释放自有像素）。</summary>
    public static SurfaceFrameComposeAttempt Aborted(
        string reason, int glassSlotDisabled,
        IReadOnlyDictionary<string, SurfaceCardFace> faces, Bitmap? pageField,
        List<SurfaceDegradation> degradations)
        => new(SurfaceFrameComposeStatus.Aborted, SurfaceFrameSnapshot.Empty, reason, glassSlotDisabled,
            faces, pageField, degradations);

    /// <summary>丢弃未成品的自有像素（CPU 面 + 页场）。引擎面是借用的，不释放。</summary>
    public void ReleaseUncommitted()
    {
        foreach (var face in Faces.Values) face.Release();
        PageField?.Dispose();
    }
}
