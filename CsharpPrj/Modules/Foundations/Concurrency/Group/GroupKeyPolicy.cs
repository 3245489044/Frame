using System;
using System.Collections.Concurrent;

namespace Modules.Concurrency;

/// <summary>默认组键策略：{scope}:{planKey}:g{attempt} 的**派生键**（键派生委托注入，禁手写拼接）。
/// <para>同一策略实例是**序号唯一所有者**：同输入同 scope 的重复分发由本类递增序号，
/// 得到不同组键（否则第二次分发被「组已存在」误判）。显式 <paramref name="attempt"/> &gt; 0 时以调用方为准。</para>
/// <para>序号账有界（FIFO 淘汰），长驻宿主不随分发次数无限增长。</para></summary>
public sealed class PlanScopedGroupKeyPolicy : IGroupKeyPolicy
{
    private const int MaxTrackedKeys = 8192;
    private readonly ConcurrentDictionary<string, int> _sequence = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _order = new();
    private readonly Func<string?[], string>? _derive;

    /// <param name="derive">结构派生委托（单实现：宿主注入 <c>Modules.Governance.LogicalKey.Of</c>）。
    /// 内核只依赖 BCL，禁直接引用治理模块；未装配 ⇒ 显式失败（不静默回退到手写拼接）。</param>
    public PlanScopedGroupKeyPolicy(Func<string?[], string>? derive = null) => _derive = derive;

    public string For(string scopeKey, SplitPlan plan, int attempt = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        ArgumentNullException.ThrowIfNull(plan);

        var sequenceKey = scopeKey + "|" + plan.PlanKey;
        var index = attempt > 0
            ? attempt
            : _sequence.AddOrUpdate(sequenceKey, 0, static (_, current) => current + 1);

        if (attempt <= 0)
        {
            _order.Enqueue(sequenceKey);
            // 有界：超限时淘汰最旧键（重新从 0 计数；键本身含 planKey，漂移面可忽略）。
            while (_order.Count > MaxTrackedKeys && _order.TryDequeue(out var oldest))
            {
                _sequence.TryRemove(oldest, out _);
            }
        }

        // F-08：组键由结构事实派生（LogicalKey 单实现，24 hex），禁手写拼接；序号账语义不变（同 scope 重派仍递增）。
        if (_derive is null)
            throw new InvalidOperationException(
                "组键派生未装配：须注入结构键派生委托（Modules.Governance.LogicalKey.Of）；内核禁手写拼接。");

        return _derive(new[] { scopeKey, plan.PlanKey, $"g{Math.Max(0, index)}" });
    }

    /// <summary>成员键（与组键同源派生；序号 = 成员在计划内的位置，稳定可复算）。</summary>
    public string ForMember(string scopeKey, SplitPlan plan, int index)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        ArgumentNullException.ThrowIfNull(plan);

        if (_derive is null)
            throw new InvalidOperationException(
                "成员键派生未装配：须注入结构键派生委托（Modules.Governance.LogicalKey.Of）；内核禁手写拼接。");

        return _derive(new[] { scopeKey, plan.PlanKey, $"m{Math.Max(0, index)}" });
    }
}
