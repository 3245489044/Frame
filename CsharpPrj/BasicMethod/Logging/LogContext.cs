#nullable enable

using System.Threading;

namespace Common.Diagnostics;

/// <summary>
/// 日志事实上下文（ambient）：一次操作一条可检索轨迹。
/// <para>
/// 为什么放在 BasicMethod.Logging：<see cref="LogRepository"/> 是唯一写入面，必须能在不引用
/// PlaceholderFramework 的前提下读取 trace/fact；PlaceholderFramework 的 <c>LogScope</c> 只是本类的
/// 作用域包装（单一状态源，不另存一份）。
/// </para>
/// <para>
/// AsyncLocal 只沿逻辑执行链流动；需要跨原始线程时由调用方用 <see cref="Run"/> 显式传递，
/// 禁止假设线程本地自动继承。
/// </para>
/// </summary>
public sealed class LogContextState
{
    /// <summary>一次操作/一条链路的追踪号（进程内单调，跨模块共享同一字符串）。</summary>
    public string? TraceId { get; init; }

    /// <summary>事实键（同一根因/同一业务对象稳定不变；用于跨层引用）。</summary>
    public string? FactKey { get; init; }

    /// <summary>当前阶段（boot/attach/execute/verify…；仅作检索维度，不参与判据）。</summary>
    public string? Phase { get; init; }

    /// <summary>命令序号（脚本执行链用；无则 absent）。</summary>
    public int? CommandIndex { get; init; }

    /// <summary>主体（节点键/控件名/task key；用于把同一对象的行串起来）。</summary>
    public string? Subject { get; init; }
}

/// <summary>日志事实上下文的唯一 ambient 承载者。</summary>
public static class LogContext
{
    private static readonly AsyncLocal<LogContextState?> CurrentState = new();

    /// <summary>当前上下文（无作用域时为 null）。</summary>
    public static LogContextState? Current => CurrentState.Value;

    /// <summary>进入一个上下文作用域；Dispose 恢复上一层（可嵌套）。</summary>
    public static IDisposable Begin(LogContextState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var prior = CurrentState.Value;
        CurrentState.Value = state;
        return new Scope(prior);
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

    private sealed class Scope : IDisposable
    {
        private readonly LogContextState? _prior;
        private bool _disposed;

        internal Scope(LogContextState? prior) => _prior = prior;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentState.Value = _prior;
        }
    }
}
