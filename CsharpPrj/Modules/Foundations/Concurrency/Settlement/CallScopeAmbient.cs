using System;
using System.Threading;

namespace Modules.Concurrency.Settlement;

/// <summary>
/// 本轮调用作用域的 **ambient 通道**（唯一入口）——深层执行端（网关 / 工具执行）经此取租约，
/// 不必逐层透传作用域句柄。
/// <para>
/// 纪律：① 进入/退出由结算闸门（<see cref="RunCallSettlementGate"/>）单点负责，调用方只读取；
/// ② 无作用域 ⇒ <see cref="NullCallScope"/>（零开销，不伪造账目）；
/// ③ AsyncLocal 语义：嵌套作用域/轮次自动恢复外层。
/// </para>
/// </summary>
public static class CallScopeAmbient
{
    private static readonly AsyncLocal<ICallScope?> Ambient = new();

    /// <summary>当前调用作用域（无 ⇒ 空作用域）。</summary>
    public static ICallScope Current => Ambient.Value ?? NullCallScope.Instance;

    /// <summary>是否存在真实作用域（空作用域 ⇒ false，供零开销快判）。</summary>
    public static bool IsAttached => Ambient.Value is not null;

    /// <summary>进入作用域；Dispose 恢复外层。</summary>
    public static IDisposable Enter(ICallScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var prior = Ambient.Value;
        Ambient.Value = scope;
        return new Handle(prior);
    }

    private sealed class Handle : IDisposable
    {
        private readonly ICallScope? _prior;
        private bool _disposed;

        public Handle(ICallScope? prior) => _prior = prior;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Ambient.Value = _prior;
        }
    }
}
