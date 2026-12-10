using System;
using System.Threading;
using System.Threading.Tasks;

namespace UniversalWorkflowFramework.Presence;

/// <summary>写后读自证回执（WriteFace + 探针结果 + 失败原因码）。</summary>
/// <param name="WriteFace">写面标识（例如 task:ur_tasks）。</param>
/// <param name="Probe">读面探针结果。</param>
/// <param name="Sequence">写后版本/序号（探针给出）。</param>
/// <param name="Ok">读面是否已证实可见。</param>
/// <param name="ReasonCode">失败原因码（Ok=false 时非空）。</param>
public sealed record WriteReadReceipt(
    string WriteFace,
    PresenceProbeResult Probe,
    long Sequence,
    bool Ok,
    string? ReasonCode);

/// <summary>
/// 写后读自证：写面成功之后，用「消费方同一探针」立即复算读面可见性。
/// <para>缺这一层 ⇒「入队成功」不蕴含「发送时读得到」（判据读相位 ≠ 产物生成相位）。</para>
/// </summary>
public interface IWriteReadSelfCheck
{
    /// <summary>复算一次写后可见性。</summary>
    /// <param name="writeFace">写面标识。</param>
    /// <param name="probe">消费方同一探针。</param>
    /// <param name="key">写入键。</param>
    /// <param name="ct">取消令牌。</param>
    Task<WriteReadReceipt> VerifyAsync(
        string writeFace, IPresenceProbe<string> probe, string key, CancellationToken ct = default);
}

/// <summary>写后读自证默认实现（唯一实现点；域只提供探针适配器）。</summary>
public sealed class WriteReadSelfCheck : IWriteReadSelfCheck
{
    /// <summary>写成功但读面不可见（写读分叉）。</summary>
    public const string DivergedCode = "write-read-face-diverged";

    /// <inheritdoc />
    public async Task<WriteReadReceipt> VerifyAsync(
        string writeFace, IPresenceProbe<string> probe, string key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var result = await probe.ProbeAsync(key, ct).ConfigureAwait(false);
        var ok = result.State == PresenceState.Present;
        var reason = ok
            ? null
            : result.State == PresenceState.Absent
                ? DivergedCode
                : result.ReasonCode ?? PresenceReasonCodes.ReadFailed;
        return new WriteReadReceipt(writeFace, result, result.Revision, ok, reason);
    }
}
