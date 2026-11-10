using System;
using System.Threading;

namespace Modules.Governance;

/// <summary>
/// 当前执行凭证的显式作用域（唯一写入点 = 任务/会话边界；Dispose 恢复前值）。
/// <para>只承载「身份与预算边界」的投影（深度/跳数/父键/作用域），不承载任何计数——
/// 计数唯一权威仍是 <see cref="ILimitKernel"/>。深度只能经 <see cref="ExecutionTicket.Child"/> 派生。</para>
/// </summary>
public static class ExecutionTicketScope
{
    private static readonly AsyncLocal<ExecutionTicket?> CurrentTicket = new();

    /// <summary>当前凭证（未进入作用域 ⇒ null；调用方须按「缺凭证」拒绝，禁默认 0）。</summary>
    public static ExecutionTicket? Current => CurrentTicket.Value;

    /// <summary>进入凭证作用域；返回句柄，Dispose 恢复前值（嵌套安全）。</summary>
    public static IDisposable Enter(ExecutionTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var previous = CurrentTicket.Value;
        CurrentTicket.Value = ticket;
        return new Lease(previous);
    }

    private sealed class Lease : IDisposable
    {
        private readonly ExecutionTicket? _previous;
        private bool _disposed;

        public Lease(ExecutionTicket? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentTicket.Value = _previous;
        }
    }
}
