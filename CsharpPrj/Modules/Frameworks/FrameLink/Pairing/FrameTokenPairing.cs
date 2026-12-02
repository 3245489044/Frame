#nullable enable

using System;
using System.Collections.Generic;
using Modules.Hardware.Graphics;

namespace Modules.Frameworks.FrameLink.Pairing;

/// <summary>
/// 请求 ↔ 产出帧 的**统一配对契约**：单卡、批量与批量桥入口共用同一实现，
/// 任何一路都不得再写一份自己的配对逻辑。
/// <para>
/// 事实前提：引擎回读是异步 FIFO。一次调用返回的帧可能属于**上一拍**（甚至上一尺寸、别的控件）的请求；
/// 帧自带的 token 才是它真正的内容身份，响应顺序/调用顺序都不是。
/// </para>
/// <para>
/// <b>契约（宁可不给，不要给错）</b>：只有当帧 token 与本卡请求 token **同期**时，才允许把它的像素交给这张卡
/// （引擎未回填 token 属无法判定，沿用请求 token 的既有兼容语义）。
/// 找不到与本卡请求同期的帧时，正确结论是 <see cref="FramePairingPolicy.NotReadyReason"/>（not-ready）：
/// 保持上一帧或留空并记账，<b>不得把"最近的一帧"塞给当前卡</b>。少一帧只是短暂空面（调用方回退载体绘制），
/// 错帧却会把别的控件的像素贴到本卡上（内容错位、闪一下别的卡），还会以错误 token 进缓存被长期复用。
/// </para>
/// </summary>
public static class FrameTokenPairing
{
    /// <summary>
    /// 这一帧能否交给请求 token 为 <paramref name="requestedToken"/> 的卡。
    /// <para>判定实现下沉自 <see cref="FrameDeliveryLedger.Claims"/>：交付判据与交付账本必须同源。</para>
    /// </summary>
    public static bool Claims(string requestedToken, string frameToken)
        => FrameDeliveryLedger.Claims(requestedToken, frameToken);

    /// <summary>
    /// owner 优先的交付判据：两侧 subject 都非空且相等即认领（帧是该卡自己上一拍的提交）；
    /// 否则退回内容 token 判等。实现单源仍是 <see cref="FrameDeliveryLedger.Claims"/>。
    /// </summary>
    public static bool Claims(
        string requestedToken, string frameToken, string requestedSubject, string frameSubject)
        => FrameDeliveryLedger.Claims(requestedToken, frameToken, requestedSubject, frameSubject);

    /// <summary>
    /// 批量配对：按 token 就地改写 <paramref name="frames"/>（与 <paramref name="tokens"/> 同序），并回填瞬态原因码。
    /// <para>
    /// 认领规则：错位帧先摘进待认领池（按它自己的 token 归属），再由缺帧且原因为「瞬态」的卡按 token 认领；
    /// 最终仍缺帧的卡标记 <see cref="FramePairingPolicy.NotReadyReason"/>。真实故障（端口异常/超限/设备丢失…）
    /// 保留原归因，不被配对覆盖。
    /// </para>
    /// </summary>
    /// <typeparam name="TFrame">帧类型（由宿主提供帧 token 读取）。</typeparam>
    /// <param name="tokens">逐卡请求 token（从 0 开始，长度 ≥ <paramref name="count"/>）。</param>
    /// <param name="frames">逐卡帧（就地改写；错位帧会被摘成 null 并重新分配到它真正的卡）。</param>
    /// <param name="reasons">逐卡原因（就地回填；只覆盖瞬态原因）。</param>
    /// <param name="start">首卡在 <paramref name="frames"/>/<paramref name="reasons"/> 中的下标。</param>
    /// <param name="count">本批卡数。</param>
    /// <param name="tokenOf">帧 token 读取（宿主侧类型形状，不引入域类型）。</param>
    /// <param name="policy">配对策略（原因码 + 瞬态判据，全部由宿主词表给出）。</param>
    public static FramePairingResult PairBatch<TFrame>(
        IReadOnlyList<string> tokens, TFrame?[] frames, string[] reasons, int start, int count,
        Func<TFrame, string> tokenOf, in FramePairingPolicy policy)
        => PairBatch(tokens, null, frames, reasons, start, count, tokenOf, null, policy);

    /// <summary>
    /// owner 感知的批量配对：subject 两侧都非空且相等即视为「本卡自己的帧」，不再摘进待认领池。
    /// <para>其余规则与 <see cref="PairBatch{TFrame}(IReadOnlyList{string},TFrame?[],string[],int,int,Func{TFrame,string},in FramePairingPolicy)"/> 完全相同。</para>
    /// </summary>
    /// <param name="subjects">逐卡请求 subject（null ⇒ 全部按空处理，退化为 token 判等）。</param>
    /// <param name="subjectOf">帧 subject 读取（null ⇒ 全部按空处理）。</param>
    public static FramePairingResult PairBatch<TFrame>(
        IReadOnlyList<string> tokens, IReadOnlyList<string>? subjects, TFrame?[] frames, string[] reasons,
        int start, int count, Func<TFrame, string> tokenOf, Func<TFrame, string>? subjectOf,
        in FramePairingPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(reasons);
        ArgumentNullException.ThrowIfNull(tokenOf);
        ArgumentNullException.ThrowIfNull(policy.IsTransient);

        Dictionary<string, TFrame>? quarantined = null;
        var reassigned = 0;
        var duplicates = 0;
        for (var i = 0; i < count; i++)
        {
            var frame = frames[start + i];
            if (frame is null) continue;
            var frameToken = tokenOf(frame);
            var requestedSubject = SubjectAt(subjects, i);
            var frameSubject = subjectOf is null ? string.Empty : subjectOf(frame);
            if (Claims(tokens[i], frameToken, requestedSubject, frameSubject)) continue;

            frames[start + i] = default;
            quarantined ??= new Dictionary<string, TFrame>(StringComparer.Ordinal);
            if (quarantined.TryAdd(frameToken, frame))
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
        var filledFromFailure = 0;
        var pending = 0;
        for (var i = 0; i < count; i++)
        {
            if (frames[start + i] is not null || !IsFillable(reasons[start + i], policy)) continue;

            var hadFailure = !string.IsNullOrEmpty(reasons[start + i]);
            if (quarantined.Remove(tokens[i], out var matched))
            {
                frames[start + i] = matched;
                reasons[start + i] = string.Empty;
                if (hadFailure) filledFromFailure++;
                continue;
            }

            // 引擎已报瞬态未就绪 ⇒ 保持原码；否则补成同一个瞬态码（不回退成“失败”）。
            if (!hadFailure) reasons[start + i] = policy.NotReadyReason;
            pending++;
        }

        return new FramePairingResult(reassigned, duplicates, filledFromFailure, pending);
    }

    private static string SubjectAt(IReadOnlyList<string>? subjects, int index)
        => subjects is not null && index < subjects.Count ? subjects[index] ?? string.Empty : string.Empty;

    /// <summary>
    /// 可以被「按 token 补帧」覆盖的原因：瞬态未就绪/积压/响应少卡（取消除外）。
    /// </summary>
    private static bool IsFillable(string reason, in FramePairingPolicy policy)
        => string.IsNullOrEmpty(reason)
           || string.Equals(reason, policy.BatchCardMissingReason, StringComparison.Ordinal)
           || (policy.IsTransient(reason) && !policy.IsCancelled(reason));
}

/// <summary>
/// 配对策略：原因码与判据全部由宿主词表注入（本工程不内置任何业务词）。
/// </summary>
/// <param name="NotReadyReason">没配到本卡请求帧时的原因码（瞬态：下一拍会再来）。</param>
/// <param name="BatchCardMissingReason">响应少卡的原因码（可被按 token 补帧覆盖）。</param>
/// <param name="CancelledReason">外部取消的原因码（未完成，不是失败；不得被配对补帧）。</param>
/// <param name="IsTransient">瞬态判据（宿主词表唯一实现）。</param>
public readonly record struct FramePairingPolicy(
    string NotReadyReason,
    string BatchCardMissingReason,
    string CancelledReason,
    Func<string, bool> IsTransient)
{
    /// <summary>是否被外部取消（ordinal 等值；与瞬态分开，不得触发回退）。</summary>
    public bool IsCancelled(string reason)
        => string.Equals(reason, CancelledReason, StringComparison.Ordinal);
}

/// <summary>批量配对结果（每一项都是可数判据）。</summary>
/// <param name="Reassigned">被摘出并改派的错位帧数（改前这些帧会被当前卡取走）。</param>
/// <param name="Duplicates">同 token 重复帧数（同内容多卡，直接丢弃）。</param>
/// <param name="FilledFromFailure">靠配对池补回、原本带瞬态原因码的卡数。</param>
/// <param name="Pending">本批最终没拿到自己那一帧、被标记 not-ready 的卡数。</param>
public readonly record struct FramePairingResult(
    int Reassigned, int Duplicates, int FilledFromFailure, int Pending);
