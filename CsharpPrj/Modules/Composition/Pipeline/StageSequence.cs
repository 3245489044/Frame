using System;
using System.Collections.Generic;

namespace Modules.Pipeline;

/// <summary>一次阶段失败：阶段名是排查主键，异常保留原始实例（调用方负责展开包装）。</summary>
public readonly record struct StageFailure(string Stage, Exception Error);

/// <summary>
/// 有序阶段执行器：按名执行 + 失败账本 + 可选故障注入。
/// <para>只做“阶段名 → 动作”的机械执行，不定义阶段清单、不决定业务顺序——
/// 阶段表与顺序属于调用方（领域知识），本类型保证三件事：</para>
/// <list type="number">
///   <item>执行前记录 <see cref="CurrentStage"/>，异常时能回答“死在哪一段”；</item>
///   <item>每次失败恰好入账一次（<see cref="Failures"/>/<see cref="LastFailure"/>），不靠调用方重复记录；</item>
///   <item>可选故障注入（测试用）：命中阶段名时在动作前抛出，验证“阶段失败也要留痕”。</item>
/// </list>
/// <para>默认失败即停（与资源释放的 fail-fast 口径一致）；需要“软失败继续”的调用方显式
/// <c>continueOnFailure: true</c>，并在 <see cref="Failures"/> 里读结果。</para>
/// </summary>
public sealed class StageSequence
{
    private readonly List<StageFailure> _failures = new();
    private readonly object _failureGate = new();
    private readonly Action<StageFailure>? _onFailure;
    private readonly Func<string, bool>? _faultInjection;
    private readonly bool _continueOnFailure;

    /// <param name="onFailure">失败观察者（每条失败调用一次；通常用于落日志/状态，不得再抛）。</param>
    /// <param name="faultInjection">故障注入判据：返回 true 的阶段名在动作前抛出（生产路径传 null）。</param>
    /// <param name="continueOnFailure">true = 记录后继续下一阶段；false = 记录后原样上抛（默认）。</param>
    public StageSequence(
        Action<StageFailure>? onFailure = null,
        Func<string, bool>? faultInjection = null,
        bool continueOnFailure = false)
    {
        _onFailure = onFailure;
        _faultInjection = faultInjection;
        _continueOnFailure = continueOnFailure;
    }

    /// <summary>最近进入的阶段名；未开始时为空串。</summary>
    public string CurrentStage { get; private set; } = string.Empty;

    /// <summary>全部失败（按发生顺序的快照）。</summary>
    public IReadOnlyList<StageFailure> Failures
    {
        get { lock (_failureGate) return _failures.ToArray(); }
    }

    public int FailureCount
    {
        get { lock (_failureGate) return _failures.Count; }
    }

    /// <summary>最近一次失败；无失败为 null。</summary>
    public StageFailure? LastFailure
    {
        get { lock (_failureGate) return _failures.Count > 0 ? _failures[^1] : null; }
    }

    /// <summary>只登记阶段名、不执行动作（供调用方包住自己的 try/catch 块）。</summary>
    public void Enter(string stage) => CurrentStage = stage ?? string.Empty;

    /// <summary>
    /// 执行一个阶段；成功返回 true。失败时先入账（含观察者），再按
    /// <c>continueOnFailure</c> 决定上抛或返回 false。
    /// </summary>
    public bool Run(string stage, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Enter(stage);

        try
        {
            if (_faultInjection is not null && _faultInjection(stage))
                throw new InvalidOperationException($"injected failure at stage '{stage}'");

            action();
            return true;
        }
        catch (Exception ex)
        {
            var failure = new StageFailure(stage, ex);
            lock (_failureGate) _failures.Add(failure);
            _onFailure?.Invoke(failure);
            if (!_continueOnFailure) throw;
            return false;
        }
    }

    /// <summary>
    /// 登记一个不在 <see cref="Run"/> 内部发生的失败（后台线程续体、调用方 catch 到的逃逸异常）。
    /// <para>与 <see cref="Run"/> 共用同一账本与观察者：失败只有一本账，不需要调用方另建计数器。</para>
    /// </summary>
    public void RecordExternal(string stage, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var failure = new StageFailure(stage ?? string.Empty, error);
        lock (_failureGate) _failures.Add(failure);
        _onFailure?.Invoke(failure);
    }

    /// <summary>清空账本与当前阶段（不触碰任何外部资源）。</summary>
    public void Reset()
    {
        lock (_failureGate) _failures.Clear();
        CurrentStage = string.Empty;
    }
}
