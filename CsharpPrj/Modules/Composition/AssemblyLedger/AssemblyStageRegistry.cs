#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Composition.Assembly;

/// <summary>已登记的一条装配阶段：名称 + 阶段带 + 登记序 + 执行体（顺序由前两者唯一决定）。</summary>
public sealed record AssemblyStage(
    string Name,
    AssemblyStagePhase Phase,
    long Sequence,
    Func<IServiceProvider, CancellationToken, Task> Execute);

/// <summary>
/// 装配阶段登记表 —— 阶段带、登记序与名称唯一性的唯一声明面。
/// <para>本类只做「登记 → 有序快照」，不含执行循环：执行体仍归宿主既有执行器，避免造第二套执行器。</para>
/// <para>与 <c>Share.Composition.AssemblyFramework.AssemblyPhaseRunner</c> 的分工：那个自带执行循环与串行门，
/// 且以「组合根相位」为轴、不接受命名；本类只出顺序快照并强制名称唯一，供既有执行器消费。</para>
/// <para>同名登记直接抛错：旧实现以名称作结果字典键，同名会静默覆盖并使计数变小。</para>
/// <para>快照顺序 = 阶段带全序 → 同阶段登记序；不再依赖任何容器的枚举顺序。</para>
/// </summary>
public sealed class AssemblyStageRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AssemblyStage> _byName = new(StringComparer.Ordinal);
    private readonly List<AssemblyStage> _stages = new();
    private long _nextSequence;

    /// <summary>登记一条阶段（异步执行体）。</summary>
    /// <exception cref="InvalidOperationException">同名已登记。</exception>
    public AssemblyStageRegistry Register(
        AssemblyStagePhase phase,
        string name,
        Func<IServiceProvider, CancellationToken, Task> execute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(execute);

        lock (_gate)
        {
            if (_byName.TryGetValue(name, out var existing))
                throw new InvalidOperationException(
                    $"装配阶段重复登记：'{name}' 已登记于阶段 {existing.Phase}；同名会静默覆盖结果，故拒绝。");

            var stage = new AssemblyStage(name, phase, _nextSequence++, execute);
            _byName.Add(name, stage);
            _stages.Add(stage);
            return this;
        }
    }

    /// <summary>登记一条阶段（同步执行体）。</summary>
    public AssemblyStageRegistry Register(
        AssemblyStagePhase phase,
        string name,
        Action<IServiceProvider, CancellationToken> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return Register(phase, name, (provider, cancellationToken) =>
        {
            execute(provider, cancellationToken);
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// 旧 <c>int Priority</c> 兼容入口：按 <see cref="AssemblyStagePhaseContract"/> 映射后转发到阶段登记。
    /// <para>兼容期专用；新调用方直接使用 <see cref="AssemblyStagePhase"/>。超表抛 <see cref="ArgumentOutOfRangeException"/>。</para>
    /// </summary>
    public AssemblyStageRegistry RegisterLegacyPriority(
        int priority,
        string name,
        Func<IServiceProvider, CancellationToken, Task> execute)
        => Register(AssemblyStagePhaseContract.FromLegacyPriority(priority), name, execute);

    /// <inheritdoc cref="RegisterLegacyPriority(int, string, Func{IServiceProvider, CancellationToken, Task})"/>
    public AssemblyStageRegistry RegisterLegacyPriority(
        int priority,
        string name,
        Action<IServiceProvider, CancellationToken> execute)
        => Register(AssemblyStagePhaseContract.FromLegacyPriority(priority), name, execute);

    /// <summary>按「阶段全序 → 同阶段登记序」给出只读快照（副本；登记后继续调用不影响已有快照）。</summary>
    public IReadOnlyList<AssemblyStage> Snapshot()
    {
        lock (_gate)
            return _stages.OrderBy(stage => stage.Phase).ThenBy(stage => stage.Sequence).ToArray();
    }

    /// <summary>名称 → 阶段（诊断/投影用，不参与排序）。</summary>
    public bool TryGetPhase(string name, out AssemblyStagePhase phase)
    {
        lock (_gate)
        {
            if (_byName.TryGetValue(name, out var stage))
            {
                phase = stage.Phase;
                return true;
            }

            phase = default;
            return false;
        }
    }

    /// <summary>名称 → 阶段；未登记即抛（缺登记是接线错误，不静默降级）。</summary>
    public AssemblyStagePhase PhaseOf(string name)
        => TryGetPhase(name, out var phase)
            ? phase
            : throw new KeyNotFoundException($"装配阶段 '{name}' 未登记。");

    public int Count
    {
        get { lock (_gate) return _stages.Count; }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byName.Clear();
            _stages.Clear();
            _nextSequence = 0;
        }
    }
}
