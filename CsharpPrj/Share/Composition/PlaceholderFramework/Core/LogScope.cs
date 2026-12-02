#nullable enable

using System.Threading;
using Common.Diagnostics;

namespace Common.PlaceholderFramework.Core;

/// <summary>
/// 日志作用域（PlaceholderFramework 侧包装）：把 <see cref="LogContext"/> 的 ambient 状态
/// 变成可读的 <c>TraceId / FactKey</c>，供事实作用域与调用点使用。
/// </summary>
public sealed class LogScope : IDisposable
{
    private static long _sequence;
    private readonly IDisposable _contextScope;
    private bool _disposed;

    private LogScope(string traceId, string? factKey, string? phase, string? subject, IDisposable contextScope)
    {
        TraceId = traceId;
        FactKey = factKey;
        Phase = phase;
        Subject = subject;
        _contextScope = contextScope;
    }

    public string TraceId { get; }

    public string? FactKey { get; private set; }

    public string? Phase { get; }

    public string? Subject { get; }

    /// <summary>进入一个新作用域；无显式 traceId 时复用当前上下文，仍无则生成 <c>log-{seq:D8}</c>。</summary>
    public static LogScope Begin(string? phase = null, string? subject = null, string? traceId = null)
    {
        var current = LogContext.Current;
        var effectiveTrace = traceId
            ?? current?.TraceId
            ?? $"log-{Interlocked.Increment(ref _sequence):D8}";

        var state = new LogContextState
        {
            TraceId = effectiveTrace,
            RunId = current?.RunId,
            RoundId = current?.RoundId,
            FactKey = current?.FactKey,
            Phase = phase ?? current?.Phase,
            Subject = subject ?? current?.Subject,
            CommandIndex = current?.CommandIndex,
        };

        return new LogScope(effectiveTrace, state.FactKey, state.Phase, state.Subject, LogContext.Begin(state));
    }

    /// <summary>给当前作用域挂事实键（同一对象/同一根因跨多层共享）。</summary>
    public LogScope SetFact(string? factKey)
    {
        FactKey = factKey;
        var current = LogContext.Current;
        if (current is not null)
        {
            // LogContextState 是 init-only；用嵌套作用域推进新状态，旧状态由外层 Dispose 恢复。
            var state = new LogContextState
            {
                TraceId = current.TraceId,
                RunId = current.RunId,
                RoundId = current.RoundId,
                FactKey = factKey ?? current.FactKey,
                Phase = current.Phase,
                Subject = current.Subject,
                CommandIndex = current.CommandIndex,
            };
            LogContext.Begin(state);
        }
        return this;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _contextScope.Dispose();
    }
}
