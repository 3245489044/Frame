using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>反应式规则派发结果：已执行/被守卫抑制/未声明或无处理器，宿主据此记账与告警。</summary>
public sealed record ReactiveDispatchResult(
    IReadOnlyList<ReactiveTriggerDecision> Executed,
    IReadOnlyList<string> Suppressed,
    IReadOnlyList<string> Unhandled);

/// <summary>
/// 通用反应式规则派发：按计划顺序先过派发守卫，再校验动作是否声明/有处理器，最后执行动作；
/// 规则与动作语义完全由调用方提供，内核不解释动作名。
/// </summary>
public static class ReactiveDispatchDispatcher
{
    public static ReactiveDispatchResult Dispatch(
        ReactiveTriggerPlan plan,
        DispatchGuardState guard,
        string scopeKey,
        string eventKey,
        DateTimeOffset now,
        IReadOnlyDictionary<string, Action<ReactiveTriggerDecision>> handlers,
        Func<string, bool>? isDeclared = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(handlers);
        var executed = new List<ReactiveTriggerDecision>();
        var suppressed = new List<string>();
        var unhandled = new List<string>();
        foreach (var trigger in plan.Triggered)
        {
            if (!guard.TryAcquire(trigger.RuleId, scopeKey, eventKey, now, out var suppressReason))
            {
                suppressed.Add(trigger.RuleId + ":" + suppressReason);
                continue;
            }
            if (isDeclared is not null && !isDeclared(trigger.Action) || !handlers.TryGetValue(trigger.Action, out var handler))
            {
                unhandled.Add(trigger.Action);
                continue;
            }
            handler(trigger);
            executed.Add(trigger);
        }
        return new ReactiveDispatchResult(executed, suppressed, unhandled);
    }
}
