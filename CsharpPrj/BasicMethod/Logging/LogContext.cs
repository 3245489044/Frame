#nullable enable

namespace Common.Diagnostics;

/// <summary>
/// 日志事实上下文（ambient）：<see cref="TraceScope"/> 的日志侧只读视图。
/// <para>
/// 为什么放在 BasicMethod.Logging：<see cref="LogRepository"/> 是唯一写入面，必须能在不引用
/// PlaceholderFramework 的前提下读取 trace/fact。本类不再持有第二份 AsyncLocal —— 状态源 = <see cref="TraceScope"/>。
/// </para>
/// </summary>
public sealed class LogContextState
{
    /// <summary>一次操作/一条链路的追踪号（与事件行 <c>TraceId</c> 同源）。</summary>
    public string? TraceId { get; init; }

    /// <summary>运行标识（跨轮聚合维度）。</summary>
    public string? RunId { get; init; }

    /// <summary>轮次标识（单轮回溯维度）。</summary>
    public string? RoundId { get; init; }

    /// <summary>事实键（同一根因/同一业务对象稳定不变；用于跨层引用）。</summary>
    public string? FactKey { get; init; }

    /// <summary>当前阶段（boot/attach/execute/verify…；仅作检索维度，不参与判据）。</summary>
    public string? Phase { get; init; }

    /// <summary>命令序号（脚本执行链用；无则 absent）。</summary>
    public int? CommandIndex { get; init; }

    /// <summary>主体（节点键/控件名/task key；用于把同一对象的行串起来）。</summary>
    public string? Subject { get; init; }
}

/// <summary>日志事实上下文的适配器：读写同一份 <see cref="TraceScope"/> 状态。</summary>
public static class LogContext
{
    /// <summary>当前上下文（无作用域时为 null）。</summary>
    public static LogContextState? Current
    {
        get
        {
            var state = TraceScope.Current;
            if (state is null) return null;
            return new LogContextState
            {
                TraceId = state.TraceId,
                RunId = state.RunId,
                RoundId = state.RoundId,
                FactKey = state.FactKey,
                Phase = state.Phase,
                Subject = state.Subject,
                CommandIndex = state.CommandIndex,
            };
        }
    }

    /// <summary>进入一个日志上下文作用域；事件关联键（RunId/RoundId/SessionId/ScopeKey）沿用外层。</summary>
    public static IDisposable Begin(LogContextState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var current = TraceScope.Current;
        return TraceScope.Enter(new TraceState
        {
            TraceId = state.TraceId ?? current?.TraceId,
            RunId = state.RunId ?? current?.RunId,
            RoundId = state.RoundId ?? current?.RoundId,
            SessionId = current?.SessionId,
            ScopeKey = current?.ScopeKey,
            FactKey = state.FactKey,
            Phase = state.Phase,
            Subject = state.Subject,
            CommandIndex = state.CommandIndex,
        });
    }

    /// <summary>在指定上下文内执行（显式跨线程/跨 Task 传递；不继承外层）。</summary>
    public static T Run<T>(LogContextState state, Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(action);
        using var _ = Begin(state);
        return action();
    }

    /// <summary>在指定上下文内执行。</summary>
    public static void Run(LogContextState state, Action action)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(action);
        using var _ = Begin(state);
        action();
    }
}
