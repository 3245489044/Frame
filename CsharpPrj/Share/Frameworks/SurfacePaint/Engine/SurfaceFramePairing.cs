#nullable enable

using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Surface;
using Modules.Frameworks.FrameLink.Pairing;
using Modules.Frameworks.FrameLink.Reasons;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 请求 ↔ 产出帧 的**领域门面**：配对判据与批量改派已下沉到
/// <see cref="Modules.Frameworks.FrameLink.Pairing.FrameTokenPairing"/>，
/// 本类只提供表面词表（原因码 + 瞬态判据）与帧类型适配，不再保留第二份配对实现。
/// <para>
/// 事实前提：引擎回读是异步 FIFO。一次调用返回的帧可能属于**上一拍**（甚至上一尺寸、别的控件）的请求；
/// 帧自带的 <see cref="EngineSurfaceFrame.FrameToken"/> 才是它真正的内容身份，响应顺序/调用顺序都不是。
/// </para>
/// <para>
/// <b>契约（宁可不给，不要给错）</b>：帧的 owner（subject）与本卡请求 subject 相同 ⇒ 认领
/// （泳道已按卡收敛，读到的是本卡上一拍的提交）；两侧无 subject 时才退回内容 token 同期判等。
/// 找不到与本卡相关的帧时，正确结论是 <see cref="NotReadyReason"/>（not-ready）：保持上一帧或留空并记账，
/// <b>不得把"最近的一帧"塞给当前卡</b>。少一帧只是短暂空面（调用方回退载体绘制），
/// 错帧却会把别的控件的像素贴到本卡上（内容错位、闪一下别的卡），还会以错误 token 进缓存被长期复用。
/// </para>
/// </summary>
internal static class SurfaceFramePairing
{
    /// <summary>没配到本卡请求帧时的原因码（瞬态：下一拍会再来；与批量路径同一口径）。</summary>
    internal const string NotReadyReason = SurfaceFrameStatusVocabulary.NotReady;

    /// <summary>回读队列满（本拍既未提交也未读取）：同属瞬态节奏问题，与未就绪一起构成瞬态集合。</summary>
    internal const string BackloggedReason = SurfaceFrameStatusVocabulary.Backlogged;

    /// <summary>
    /// 本拍被外部取消（端口以 <see cref="OperationCanceledException"/> 表达）：未完成，不是失败。
    /// <para>与 <see cref="NotReadyReason"/> 同为「下一拍再来」，但取消在交付账本里单独留账
    /// （<c>canceled:&lt;相位&gt;</c>），不进故障分子。</para>
    /// </summary>
    internal const string CancelledReason = SurfaceFrameStatusVocabulary.Canceled;

    /// <summary>新通道首拍（已提交、无上一拍可读）：节奏类，但**不**进在途宽限（见契约表说明）。</summary>
    internal const string WarmingReason = SurfaceFrameStatusVocabulary.Warming;

    /// <summary>预热停滞（超过上限、仍无任何已交付帧）：瞬态；失败只记一次，之后只累加拍数。</summary>
    internal const string WarmingStalledReason = SurfaceFrameStatusVocabulary.WarmingStalled;

    /// <summary>「响应少卡」的原因码（生产方为批量桥）。</summary>
    internal const string BatchCardMissingReason = SurfaceFrameStatusVocabulary.BatchCardMissing;

    /// <summary>配对策略（词表注入；判据实现单源在契约层）。</summary>
    private static readonly FramePairingPolicy Policy = new(
        NotReadyReason,
        BatchCardMissingReason,
        CancelledReason,
        SurfaceFrameStatusVocabulary.IsTransient);

    /// <summary>
    /// 瞬态原因集合（唯一判据）：只有这些码表示「下一拍再来」，其余一律按真实故障处置。
    /// </summary>
    internal static bool IsTransient(string reason)
        => FrameReasonLine.IsTransient(reason, SurfaceFrameStatusVocabulary.IsTransient);

    /// <summary>
    /// 这一帧能否交给请求 token 为 <paramref name="requestedToken"/> 的卡。
    /// <para>判定实现已下沉到 <see cref="FrameTokenPairing.Claims"/>：交付判据与交付账本同源。</para>
    /// </summary>
    internal static bool Claims(string requestedToken, EngineSurfaceFrame frame)
        => FrameTokenPairing.Claims(requestedToken, frame.FrameToken);

    /// <summary>owner 优先的认领判据（帧 subject 与本卡请求 subject 相同即认领）。</summary>
    internal static bool Claims(string requestedToken, EngineSurfaceFrame frame, string requestedSubject)
        => FrameTokenPairing.Claims(requestedToken, frame.FrameToken, requestedSubject, frame.Subject);

    /// <summary>
    /// 批量配对（owner 感知）：按 token 就地改写 <paramref name="frames"/>（与 <paramref name="tokens"/> 同序），并回填瞬态原因码。
    /// <para>规则与结果口径见 <see cref="FrameTokenPairing.PairBatch{TFrame}(IReadOnlyList{string},IReadOnlyList{string}?,TFrame?[],string[],int,int,Func{TFrame,string},Func{TFrame,string}?,in FramePairingPolicy)"/>。</para>
    /// </summary>
    internal static FramePairingResult PairBatch(
        IReadOnlyList<string> tokens, IReadOnlyList<string> subjects, EngineSurfaceFrame?[] frames,
        string[] reasons, int start, int count)
        => FrameTokenPairing.PairBatch(
            tokens, subjects, frames, reasons, start, count,
            static frame => frame.FrameToken, static frame => frame.Subject, Policy);

    /// <summary>
    /// 批量配对：按 token 就地改写 <paramref name="frames"/>（与 <paramref name="tokens"/> 同序），并回填瞬态原因码。
    /// <para>规则与结果口径见 <see cref="FrameTokenPairing.PairBatch{TFrame}"/>（本方法只绑定帧类型与词表）。</para>
    /// </summary>
    internal static FramePairingResult PairBatch(
        IReadOnlyList<string> tokens, EngineSurfaceFrame?[] frames, string[] reasons, int start, int count)
        => FrameTokenPairing.PairBatch(tokens, frames, reasons, start, count, static frame => frame.FrameToken, Policy);

    /// <summary>
    /// 是否被外部取消（未完成，不是失败）。
    /// <para>与 <see cref="IsTransient"/> 分开：取消同属「下一拍再来」，但**不得**触发 CPU 回退，也不得被配额补帧。</para>
    /// </summary>
    internal static bool IsCancelled(string reason) => Policy.IsCancelled(reason);
}
