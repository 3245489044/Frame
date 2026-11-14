#nullable enable

using System;
using System.Collections.Generic;
using MathematicalAlgorithms.Surface;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 请求 ↔ 产出帧 的**统一配对契约**：单卡（<see cref="SurfaceEngineFramePump.TryFrame"/>）、
/// 帧泵批量（<see cref="SurfaceEngineFramePump.TryFrameMany"/>）与批量桥入口（<c>EngineSurfaceBridge.TryRenderMany</c>）
/// 共用同一实现，任何一路都不得再写一份自己的配对逻辑。
/// <para>
/// 事实前提：引擎回读是异步 FIFO。一次调用返回的帧可能属于**上一拍**（甚至上一尺寸、别的控件）的请求；
/// 帧自带的 <see cref="EngineSurfaceFrame.FrameToken"/> 才是它真正的内容身份，响应顺序/调用顺序都不是。
/// </para>
/// <para>
/// <b>契约（宁可不给，不要给错）</b>：只有当帧 token 与本卡请求 token **同期**时，才允许把它的像素交给这张卡
/// （引擎未回填 token 属无法判定，沿用请求 token 的既有兼容语义）。
/// 找不到与本卡请求同期的帧时，正确结论是 <see cref="NotReadyReason"/>（not-ready）：保持上一帧或留空并记账，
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

    /// <summary>
    /// 「响应少卡」的原因码：生产方是批量桥 <c>EngineSurfaceBridge.ParseBatchResponse</c>（该文件本批被另一条线独占，仍写字面量）。
    /// 本表是它在配对侧的唯一读点；生产方改引用本常量后，全仓应只剩这一处声明。
    /// </summary>
    internal const string BatchCardMissingReason = SurfaceFrameStatusVocabulary.BatchCardMissing;

    /// <summary>
    /// 瞬态原因集合（唯一判据）：只有这些码表示「下一拍再来」，其余一律按真实故障处置。
    /// <para>判据本身在契约层 <see cref="SurfaceFrameStatusVocabulary.IsTransient"/>（S3 单源）；
    /// 本方法只是它在框架侧的读点，禁在调用方另写字符串判等。</para>
    /// </summary>
    internal static bool IsTransient(string reason)
        => SurfaceFrameStatusVocabulary.IsTransient(reason);

    /// <summary>
    /// 这一帧能否交给请求 token 为 <paramref name="requestedToken"/> 的卡。
    /// <para>判定实现已下沉到 Frame 侧 <see cref="Modules.Hardware.Graphics.FrameDeliveryLedger.Claims"/>：
    /// 交付判据与交付账本（在途/冷却/留账）必须同源，本方法只做类型适配，不再保第二份字符串比较。</para>
    /// </summary>
    internal static bool Claims(string requestedToken, EngineSurfaceFrame frame)
        => Modules.Hardware.Graphics.FrameDeliveryLedger.Claims(requestedToken, frame.FrameToken);

    /// <summary>
    /// 批量配对：按 token 就地改写 <paramref name="frames"/>（与 <paramref name="tokens"/> 同序），并回填瞬态原因码。
    /// <para>
    /// 认领规则：错位帧先摘进待认领池（按它自己的 token 归属），再由缺帧且原因为「瞬态」的卡按 token 认领；
    /// 最终仍缺帧的卡标记 <see cref="NotReadyReason"/>。真实故障（端口异常/超限/设备丢失…）保留原归因，不被配对覆盖。
    /// </para>
    /// </summary>
    /// <param name="tokens">逐卡请求 token（从 0 开始，长度 ≥ <paramref name="count"/>）。</param>
    /// <param name="frames">逐卡帧（就地改写；错位帧会被摘成 null 并重新分配到它真正的卡）。</param>
    /// <param name="reasons">逐卡原因（就地回填；只覆盖瞬态原因）。</param>
    /// <param name="start">首卡在 <paramref name="frames"/>/<paramref name="reasons"/> 中的下标。</param>
    /// <param name="count">本批卡数。</param>
    internal static SurfaceFramePairingResult PairBatch(
        IReadOnlyList<string> tokens, EngineSurfaceFrame?[] frames, string[] reasons, int start, int count)
    {
        Dictionary<string, EngineSurfaceFrame>? quarantined = null;
        var reassigned = 0;
        var duplicates = 0;
        for (var i = 0; i < count; i++)
        {
            var frame = frames[start + i];
            if (frame is null) continue;
            if (Claims(tokens[i], frame)) continue;

            frames[start + i] = null;
            quarantined ??= new Dictionary<string, EngineSurfaceFrame>(StringComparer.Ordinal);
            if (quarantined.TryAdd(frame.FrameToken, frame))
            {
                reassigned++;
            }
            else
            {
                // 同 token 已在队：同内容多卡 ⇒ 像素逐字节相同，多出来的一份直接丢。
                duplicates++;
            }
        }

        if (quarantined is null)
        {
            // 全部 token 都对上（稳态）：不产生任何额外开销，也不改原因码。
            return default;
        }

        // 补帧与「记待认领」是同一次判定：一轮扫完，能认领的认领，认领不到的当场记待认领。
        // 两件事分两轮写会把「帧是否为空 + 原因是否可补」这条判据抄成两份（任一处改动即静默丢帧）。
        var filledFromFailure = 0;
        var pending = 0;
        for (var i = 0; i < count; i++)
        {
            if (frames[start + i] is not null || !IsFillable(reasons[start + i])) continue;

            var hadFailure = !string.IsNullOrEmpty(reasons[start + i]);
            if (quarantined.Remove(tokens[i], out var matched))
            {
                frames[start + i] = matched;
                reasons[start + i] = string.Empty;
                if (hadFailure) filledFromFailure++;
                continue;
            }

            // 引擎已报瞬态未就绪 ⇒ 保持原码；否则补成同一个瞬态码（不回退成“失败”）。
            if (!hadFailure) reasons[start + i] = NotReadyReason;
            pending++;
        }

        return new SurfaceFramePairingResult(reassigned, duplicates, filledFromFailure, pending);
    }

    /// <summary>
    /// 是否被外部取消（未完成，不是失败）。
    /// <para>与 <see cref="IsTransient"/> 分开：取消同属「下一拍再来」，但**不得**触发 CPU 回退，也不得被配额补帧。</para>
    /// </summary>
    internal static bool IsCancelled(string reason)
        => string.Equals(reason, CancelledReason, StringComparison.Ordinal);

    /// <summary>
    /// 可以被「按 token 补帧」覆盖的原因：瞬态未就绪/积压/响应少卡（取消除外）。
    /// <para>复用 <see cref="IsTransient"/>：此前逐条列字面量，`readback-backlogged` 漏在集合外，错位帧无法认领。</para>
    /// </summary>
    private static bool IsFillable(string reason)
        => string.IsNullOrEmpty(reason)
           || string.Equals(reason, BatchCardMissingReason, StringComparison.Ordinal)
           || (IsTransient(reason) && !IsCancelled(reason));
}

/// <summary>批量配对结果（每一项都是可数判据）。</summary>
/// <param name="Reassigned">被摘出并改派的错位帧数（改前这些帧会被当前卡取走）。</param>
/// <param name="Duplicates">同 token 重复帧数（同内容多卡，直接丢弃）。</param>
/// <param name="FilledFromFailure">靠配对池补回、原本带瞬态原因码的卡数。</param>
/// <param name="Pending">本批最终没拿到自己那一帧、被标记 not-ready 的卡数。</param>
internal readonly record struct SurfaceFramePairingResult(
    int Reassigned, int Duplicates, int FilledFromFailure, int Pending);
