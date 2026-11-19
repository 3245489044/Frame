#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using ContractFramework.Runtime;

namespace ContractFramework.Facts;

/// <summary>判据归并键：同一轴 + 同一主体 + 同一原因码视为同一条事实。</summary>
public readonly record struct JudgmentKey(string Axis, string Subject, string Code)
{
    public static JudgmentKey Of(JudgmentFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        return new JudgmentKey(fact.Axis, fact.Subject, fact.Code.IsEmpty ? "-" : fact.Code.Value);
    }
}

/// <summary>归并后的判据条目：保留首次事实与出现次数，重复不再产生新出口。</summary>
public sealed record CollectedJudgment(JudgmentFact Fact, int Occurrences);

/// <summary>
/// 一次执行内的判据收口器：把「同一失败被多层出口复述」收敛为一条事实 + 若干引用计数。
/// <para>为什么需要：现有 <see cref="JudgmentFact.Combine"/> 已能做同主体合取，但
/// <c>ScriptExecutionPort</c> 逐条 Publish，导致 Gate / Judgment / FailureRoot / Summary / Complete
/// 各层各自重算 verdict。本收集器是**唯一收口点**：各层只读 <see cref="Verdict"/>，不再各自判定。</para>
/// <para>线程安全：归并、计数与快照同一把锁。</para>
/// </summary>
public sealed class JudgmentCollector
{
    private readonly object _gate = new();
    private readonly Dictionary<JudgmentKey, CollectedJudgment> _facts = new();

    /// <summary>归并一条事实；同键重复只累加次数，不产生新条目。</summary>
    public void Add(JudgmentFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        var key = JudgmentKey.Of(fact);
        lock (_gate)
        {
            if (_facts.TryGetValue(key, out var existing))
            {
                _facts[key] = existing with { Occurrences = existing.Occurrences + 1 };
                return;
            }

            _facts.Add(key, new CollectedJudgment(fact, 1));
        }
    }

    /// <summary>别名：语义上等价于 <see cref="Add"/>，供判定出口直接调用。</summary>
    public void Publish(JudgmentFact fact) => Add(fact);

    /// <summary>去重后的事实条数（不是 Publish 调用次数）。</summary>
    public int DistinctCount
    {
        get { lock (_gate) { return _facts.Count; } }
    }

    /// <summary>全部去重事实（按归并键排序，保证快照稳定）。</summary>
    public IReadOnlyList<CollectedJudgment> Distinct
    {
        get
        {
            lock (_gate)
            {
                return _facts.OrderBy(p => p.Key.Axis, StringComparer.Ordinal)
                    .ThenBy(p => p.Key.Subject, StringComparer.Ordinal)
                    .ThenBy(p => p.Key.Code, StringComparer.Ordinal)
                    .Select(p => p.Value)
                    .ToArray();
            }
        }
    }

    /// <summary>
    /// 某一主体上的唯一结论：复用 <see cref="JudgmentFact.Combine"/>，不另造真值域。
    /// 空集返回 ⊥（无判据不作放行依据），与既有契约一致。
    /// </summary>
    public JudgmentFact Verdict(string axis, string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(axis);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);

        lock (_gate)
        {
            var facts = _facts.Values
                .Where(c => string.Equals(c.Fact.Axis, axis, StringComparison.Ordinal)
                            && string.Equals(c.Fact.Subject, subject, StringComparison.Ordinal))
                .Select(c => c.Fact)
                .ToArray();
            return JudgmentFact.Combine(axis, subject, facts);
        }
    }

    /// <summary>是否存在任何阻断事实（含 ⊥ 与不适用，均按 fail-closed 处理）。</summary>
    public bool HasBlockingFact
    {
        get { lock (_gate) { return _facts.Values.Any(c => c.Fact.Blocked); } }
    }

    /// <summary>清空本次执行的事实（供重复执行复用的收集器实例）。</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _facts.Clear();
        }
    }
}
