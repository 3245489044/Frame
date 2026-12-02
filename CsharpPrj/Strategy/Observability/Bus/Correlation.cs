using Common.Diagnostics;

namespace Strategy.Observability.Bus;

/// <summary>关联键包（E4 作用域透传负载）：应用把关联键放进来，Emit 自动捕获并落行键。</summary>
public sealed class CorrelationBag
{
    public string? TraceId { get; set; }
    public string? SessionId { get; set; }
    public string? ScopeKey { get; set; }

    /// <summary>运行标识（跨轮聚合的稳定维度；G4 补全）。</summary>
    public string? RunId { get; set; }

    /// <summary>轮次标识（文法 <c>{sessionKey}#R{n}</c>，单源 = <c>FactIds.Round</c>；G4 补全）。</summary>
    public string? RoundId { get; set; }

    /// <summary>构造关联键包（原签名；保留以维持既有烘焙消费方的二进制兼容）。</summary>
    public static CorrelationBag New(string? traceId = null, string? sessionId = null, string? scopeKey = null)
        => new() { TraceId = traceId, SessionId = sessionId, ScopeKey = scopeKey };

    /// <summary>构造关联键包（含运行/轮次维度的全量签名；五参全给，避免与三参重载歧义）。</summary>
    public static CorrelationBag New(string? traceId, string? sessionId, string? scopeKey, string? runId, string? roundId)
        => new() { TraceId = traceId, SessionId = sessionId, ScopeKey = scopeKey, RunId = runId, RoundId = roundId };

    /// <summary>运行作用域构造（命名参数友好；轮次标识文法 <c>{sessionKey}#R{n}</c>）。</summary>
    public static CorrelationBag Run(
        string runId,
        string? roundId = null,
        string? traceId = null,
        string? sessionId = null,
        string? scopeKey = null)
        => new()
        {
            TraceId = traceId,
            SessionId = sessionId,
            ScopeKey = scopeKey,
            RunId = runId,
            RoundId = roundId,
        };
}

/// <summary>
/// 关联键 ambient 的适配器：读写同一份 <see cref="TraceScope"/> 状态（不再持有第二个 AsyncLocal）。
/// 逻辑执行链内自动捕获，支持嵌套；worker 边界不显式传入时得到默认 null（配合 FlowBoundary 切断）。
/// </summary>
public static class ObsScope
{
    /// <summary>当前逻辑链上的关联键（无则 null）。</summary>
    public static CorrelationBag? Current
    {
        get
        {
            var state = TraceScope.Current;
            if (state is null) return null;
            return new CorrelationBag
            {
                TraceId = state.TraceId,
                SessionId = state.SessionId,
                ScopeKey = state.ScopeKey,
                RunId = state.RunId,
                RoundId = state.RoundId,
            };
        }
    }

    /// <summary>进入作用域；Dispose 恢复先前值（支持嵌套）。</summary>
    public static IDisposable Enter(CorrelationBag bag)
    {
        PortGuard.Required(bag, nameof(bag));
        var current = TraceScope.Current;
        return TraceScope.Enter(new TraceState
        {
            // TraceId 缺省时按「轮 → 运行」派生，保证事件行 TraceId 不为空（死列修复）。
            TraceId = bag.TraceId ?? bag.RoundId ?? bag.RunId,
            RunId = bag.RunId,
            RoundId = bag.RoundId,
            SessionId = bag.SessionId,
            ScopeKey = bag.ScopeKey,
            // 日志侧事实维度沿用外层（关联键包不承载它们）。
            FactKey = current?.FactKey,
            Phase = current?.Phase,
            Subject = current?.Subject,
            CommandIndex = current?.CommandIndex,
        });
    }
}
