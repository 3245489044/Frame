using System.Threading;
using System.Threading.Tasks;

namespace UniversalWorkflowFramework.Presence;

/// <summary>
/// 存在性只读探针（零修复、零写入、零策略）：只回答四态与结构证据。
/// <para>域实现只提供适配器；判据与文案由框架单点给出（<see cref="PresenceStateMapping"/> / <see cref="PresenceOutcomeText"/>）。</para>
/// </summary>
/// <typeparam name="TRef">引用类型（键或实体引用）。</typeparam>
public interface IPresenceProbe<in TRef>
{
    /// <summary>只读探测一次。</summary>
    /// <param name="reference">引用。</param>
    /// <param name="ct">取消令牌。</param>
    Task<PresenceProbeResult> ProbeAsync(TRef reference, CancellationToken ct = default);
}
