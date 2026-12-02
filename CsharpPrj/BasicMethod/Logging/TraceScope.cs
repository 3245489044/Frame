#nullable enable

using System.Threading;

namespace Common.Diagnostics;

/// <summary>
/// 统一追踪上下文（Frame 唯一 ambient）：日志与语义观测共同读写同一状态源。
/// <para>
/// 标识文法由上层 <c>FactIds</c> 生成（run=会话键、round=<c>会话键#R&lt;n&gt;</c>），本类只承载不派生。
/// </para>
/// </summary>
public sealed class TraceState
{
    /// <summary>链路追踪号（run 级 = runId，轮级 = roundId；日志行尾 trace= 与事件行 TraceId 同源）。</summary>
    public string? TraceId { get; init; }

    /// <summary>运行标识（会话键；跨轮聚合维度）。</summary>
    public string? RunId { get; init; }

    /// <summary>轮次标识（<c>{sessionKey}#R{n}</c>；单轮回溯维度）。</summary>
    public string? RoundId { get; init; }

    /// <summary>会话标识（通常 = runId）。</summary>
    public string? SessionId { get; init; }

    /// <summary>实体作用域键（事件 ScopeId 的归属维度）。</summary>
    public string? ScopeKey { get; init; }

    /// <summary>事实键（同一根因/同一业务对象稳定不变）。</summary>
    public string? FactKey { get; init; }

    /// <summary>当前阶段（仅作检索维度，不参与判据）。</summary>
    public string? Phase { get; init; }

    /// <summary>主体（节点键/控件名/task key）。</summary>
    public string? Subject { get; init; }

    /// <summary>命令序号（脚本执行链用；无则 absent）。</summary>
    public int? CommandIndex { get; init; }
}

/// <summary>
/// 追踪 ambient 的唯一承载者：<see cref="LogContext"/>（日志侧）与 <c>ObsScope</c>（事件侧）
/// 均改为本类的薄适配器，不再各持一份 AsyncLocal。
/// </summary>
public static class TraceScope
{
    private static readonly AsyncLocal<TraceState?> CurrentState = new();

    /// <summary>当前追踪上下文（无作用域时为 null）。</summary>
    public static TraceState? Current => CurrentState.Value;

    /// <summary>当前追踪号（无作用域时为 null）。</summary>
    public static string? TraceId => CurrentState.Value?.TraceId;

    /// <summary>进入追踪作用域；Dispose 恢复上一层（可嵌套）。</summary>
    public static IDisposable Enter(TraceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var prior = CurrentState.Value;
        CurrentState.Value = state;
        return new Scope(prior);
    }

    private sealed class Scope : IDisposable
    {
        private readonly TraceState? _prior;
        private bool _disposed;

        internal Scope(TraceState? prior) => _prior = prior;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentState.Value = _prior;
        }
    }
}
