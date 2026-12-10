using System;
using Modules.Threading.Settlement;

namespace Modules.Threading;

/// <summary>
/// 「等待结局」的**唯一转换点**：把内部实现细节枚举（<see cref="TimeoutOutcome"/> /
/// <see cref="BoundedRunOutcomeKind"/>）映射为对外唯一结局分类 <see cref="CallOutcomeKind"/>。
/// <para>为什么需要本类：两套内部枚举语义不一一对应（<c>TimeoutOutcome</c> 6 态、
/// <c>BoundedRunOutcomeKind</c> 3 态），各消费点各自折叠会产生「同一次等待两个名字」。
/// 映射集中于此，消费侧只读 <see cref="CallOutcomeKind"/>。</para>
/// <para>全函数：新增枚举成员必须在此显式补分支（禁 <c>_ =&gt;</c> 静默落成一类），
/// 否则抛 <see cref="InvalidOperationException"/> —— 分类不完备必须可见。</para>
/// </summary>
public static class OutcomeMapping
{
    /// <summary><see cref="TimeoutOutcome"/> → <see cref="CallOutcomeKind"/>（6→6，全函数）。</summary>
    public static CallOutcomeKind FromTimeoutOutcome(TimeoutOutcome outcome) => outcome switch
    {
        TimeoutOutcome.Completed => CallOutcomeKind.Completed,
        TimeoutOutcome.TimedOut => CallOutcomeKind.TimedOut,
        TimeoutOutcome.IdleHung => CallOutcomeKind.TimedOut,
        TimeoutOutcome.Cancelled => CallOutcomeKind.Canceled,
        TimeoutOutcome.Failed => CallOutcomeKind.Failed,
        TimeoutOutcome.Abandoned => CallOutcomeKind.Abandoned,
        var unknown => throw new InvalidOperationException(
            $"未知的 TimeoutOutcome: {unknown}（等待结局分类必须完备）"),
    };

    /// <summary><see cref="BoundedRunOutcomeKind"/> → <see cref="CallOutcomeKind"/>（3→3，全函数）。</summary>
    public static CallOutcomeKind FromBoundedRunOutcome(BoundedRunOutcomeKind kind) => kind switch
    {
        BoundedRunOutcomeKind.Completed => CallOutcomeKind.Completed,
        BoundedRunOutcomeKind.TimedOut => CallOutcomeKind.TimedOut,
        BoundedRunOutcomeKind.OuterCanceled => CallOutcomeKind.Canceled,
        var unknown => throw new InvalidOperationException(
            $"未知的 BoundedRunOutcomeKind: {unknown}（等待结局分类必须完备）"),
    };

    /// <summary>是否允许据此写「成功」终态（唯一判据：只有真完成）。</summary>
    public static bool AllowsSuccessWrite(CallOutcomeKind kind) => kind == CallOutcomeKind.Completed;
}
