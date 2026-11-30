using System.Threading;

namespace FrameworkAbstractions.Execution;

/// <summary>
/// 命令执行边界（唯一令牌来源）：命令协调器进入边界时写入「本次命令的取消令牌 + 截止时刻」，
/// 下游端口、持久化与业务等待只读本类，不再各自 <c>CancellationToken.None</c>。
/// <para>
/// 为什么用 <see cref="AsyncLocal{T}"/>：命令体经函数注册表（只接收参数字符串）向下调用，
/// 无法逐层加参数；环境值随 await 流动，既穿透注册表又不改第三方函数签名。
/// </para>
/// <para>
/// 纪律：令牌只由 <see cref="Enter"/> 产生；<see cref="Token"/> 在边界外返回 <see cref="CancellationToken.None"/>，
/// 调用方不得把该默认值写回业务等待（边界外调用本身即为契约违规）。
/// </para>
/// </summary>
public static class ExecutionBoundary
{
    private static readonly AsyncLocal<ScopeState?> CurrentScope = new();

    /// <summary>边界快照：令牌 + 绝对截止时刻（<see cref="DateTimeOffset.MaxValue"/> = 无上界）。</summary>
    public readonly record struct ScopeState(CancellationToken Token, DateTimeOffset Deadline)
    {
        /// <summary>距截止的剩余毫秒；无上界返回 null。</summary>
        public int? RemainingMs
        {
            get
            {
                if (Deadline == DateTimeOffset.MaxValue) return null;
                var left = (Deadline - DateTimeOffset.UtcNow).TotalMilliseconds;
                return left <= 0 ? 0 : (int)Math.Min(int.MaxValue, left);
            }
        }
    }

    /// <summary>进入命令边界；返回的令牌用于恢复上一层（支持嵌套，不叠加预算）。</summary>
    public static IDisposable Enter(CancellationToken token, long budgetMs)
    {
        var previous = CurrentScope.Value;
        var deadline = budgetMs <= 0
            ? DateTimeOffset.MaxValue
            : DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(budgetMs);
        CurrentScope.Value = new ScopeState(token, deadline);
        return new Exit(previous);
    }

    /// <summary>当前命令的取消令牌（边界外为 <see cref="CancellationToken.None"/>）。</summary>
    public static CancellationToken Token => CurrentScope.Value?.Token ?? CancellationToken.None;

    /// <summary>当前边界的剩余毫秒；无边界或无上界返回 null（调用方应使用自身缺省预算）。</summary>
    public static int? RemainingMs => CurrentScope.Value?.RemainingMs;

    /// <summary>
    /// 把请求预算夹到边界剩余值内（只允许更小）：函数层声明的 timeout 不得越过命令层 deadline。
    /// </summary>
    public static int ClampBudgetMs(int requestedMs)
    {
        var remaining = RemainingMs;
        if (remaining is not { } left) return requestedMs;
        if (requestedMs <= 0) return Math.Max(1, left);
        return Math.Max(1, Math.Min(requestedMs, left));
    }

    private sealed class Exit(ScopeState? previous) : IDisposable
    {
        private ScopeState? _previous = previous;
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentScope.Value = _previous;
        }
    }
}
