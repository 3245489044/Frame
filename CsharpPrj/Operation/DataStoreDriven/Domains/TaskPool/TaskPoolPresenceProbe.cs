using System;
using System.Threading;
using System.Threading.Tasks;
using Share.Conversation.Ports;
using UniversalWorkflowFramework.Presence;

namespace Operation.DataStoreDriven.Core;

/// <summary>
/// 任务池存在性探针适配器：把持久化端口的三态 <see cref="TaskProbe"/> 归一到
/// <see cref="PresenceProbeResult"/>（映射单点 = <see cref="PresenceStateMapping"/>）。
/// <para>与消费方 <c>ITaskQuery</c> 读的是同一个 <c>ITaskPoolPersistence</c>，即「消费方同一探针」。</para>
/// </summary>
public sealed class TaskPoolPresenceProbe : IPresenceProbe<string>
{
    private readonly Func<string, CancellationToken, Task<TaskProbe>> _probe;

    /// <summary>以持久化探针函数构造。</summary>
    /// <param name="probe">(键, 令牌) → 三态探针。</param>
    public TaskPoolPresenceProbe(Func<string, CancellationToken, Task<TaskProbe>> probe)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    /// <inheritdoc />
    public async Task<PresenceProbeResult> ProbeAsync(string reference, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reference)) return PresenceProbeResult.Absent(reference ?? string.Empty);

        try
        {
            var probe = await _probe(reference, ct).ConfigureAwait(false);
            return PresenceStateMapping.FromProbe(probe.Exists, probe.Reason) switch
            {
                PresenceState.Present => PresenceProbeResult.Present(reference, probe.Revision, probe.RevisionSupported),
                PresenceState.Unsupported => PresenceProbeResult.Unsupported(
                    reference, probe.Reason ?? PresenceReasonCodes.ProbeUnregistered),
                PresenceState.Undecidable => PresenceProbeResult.Undecidable(
                    reference, probe.Reason ?? PresenceReasonCodes.ReadFailed),
                _ => PresenceProbeResult.Absent(reference),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 读面异常 ⇒ 不可判定（异常类型随 Evidence 带出，不吞）。
            return PresenceProbeResult.Undecidable(
                reference, PresenceReasonCodes.ReadFailed, new[] { ex.GetType().Name });
        }
    }
}
