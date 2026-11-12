using System;
using Share.StateManagement;

namespace Share.AiScheduling;

/// <summary>
/// 调度状态施加端口（策略 / 执行状态写入的唯一通道）。
/// <para>
/// 纪律：状态机只裁决，不直接改宿主字段；默认实现写 <see cref="IStateFacet"/>（行为兼容），
/// 组合根可替换为「写状态 + 通知层级状态机」的实现（单写者由实现文件承载）。
/// </para>
/// </summary>
public interface ISchedulerStateApplier
{
    /// <summary>施加策略切换（唯一写点）。</summary>
    void ApplyStrategy(string strategyId, string reason);

    /// <summary>施加执行状态（唯一写点）。</summary>
    void ApplyRunStatus(string executorId, string runStatus, string reason);
}

/// <summary>
/// 默认施加器：写整体状态宿主（<see cref="IStateFacet"/>）——与旧行为等价。
/// <para>本文件是 <c>CurrentStrategyId =</c> / <c>AgentStatus[...] =</c> 的白名单写点之一。</para>
/// </summary>
public sealed class FacetSchedulerStateApplier<TState> : ISchedulerStateApplier
    where TState : IStateFacet
{
    private readonly TState _state;

    public FacetSchedulerStateApplier(TState state)
        => _state = state ?? throw new ArgumentNullException(nameof(state));

    public void ApplyStrategy(string strategyId, string reason) => _state.CurrentStrategyId = strategyId;

    public void ApplyRunStatus(string executorId, string runStatus, string reason)
        => _state.AgentStatus[executorId] = runStatus;
}