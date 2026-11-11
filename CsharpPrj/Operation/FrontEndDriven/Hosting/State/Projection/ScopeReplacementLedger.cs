#nullable enable

using FrontEndDriven.Diagnostics;

namespace FrontEndDriven.State.Projection;

/// <summary>
/// 作用域替换事务台账（进程级、纯事实）：一次 scope 渲染从「销毁旧 scope」到「新 scope 挂载 / 回滚」
/// 的整个区间都处于替换事务中，可嵌套（外层退出前不清位）。
/// <para>
/// 为什么必须存在：渲染段的时序不变量是「先销毁旧 scope → 再创建新 scope」
/// （<c>EcsGate.DoLoadAndRender</c>），因此在两次点击之间必然出现一个
/// 「旧视口已销毁、替代者尚未创建」的空窗。宿主侧归属门（<c>EngineViewportLease.HasOtherLive</c>）
/// 若只按候选表判断，会把这段空窗读成「再也没有视口」并释放进程级引擎资源——
/// 于是引擎被 <c>ShutdownCore</c> 关掉、<c>_viewportSession</c> 被清空，
/// 随后的句柄重绑入口永久失效，新 canvas 只能黑屏等下一次全量启动。
/// </para>
/// <para>
/// 本台账把「时间点上恰好还有别人」升级为「替换事务期间一律视为仍由他人接管」：
/// 事务开始置位，提交或回滚后清位。它只回答“现在是否在换人”，不持有任何引擎引用。
/// </para>
/// </summary>
public static class ScopeReplacementLedger
{
    /// <summary>可变状态容器（不声明静态可变字段，CF-W-09）。</summary>
    private sealed class LedgerState
    {
        internal int Depth;

        /// <summary>最近进入替换事务的 scope（仅用于归属门日志归因）。</summary>
        internal string Scope = "";
    }

    private static readonly LedgerState State = new();

    /// <summary>当前是否处于作用域替换事务中（含嵌套）。</summary>
    public static bool InProgress => Volatile.Read(ref State.Depth) > 0;

    /// <summary>最近进入替换事务的 scope 名（不在事务中时是上一次的值；仅供日志归因）。</summary>
    public static string CurrentScope => Volatile.Read(ref State.Scope);

    /// <summary>
    /// 进入一次替换事务；<see cref="IDisposable.Dispose"/> 即事务提交/回滚完成。
    /// 可嵌套：内外层都退出后才清位。
    /// </summary>
    public static IDisposable Begin(string scope)
    {
        Volatile.Write(ref State.Scope, scope ?? "");
        Interlocked.Increment(ref State.Depth);
        FrontEndDrivenLog.Log("ScopeReplacementLedger_begin",
            new { scope, depth = Volatile.Read(ref State.Depth) });
        return new Token(scope);
    }

    private sealed class Token : IDisposable
    {
        private readonly string _scope;
        private int _disposed;

        internal Token(string scope) => _scope = scope;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            var depth = Interlocked.Decrement(ref State.Depth);
            FrontEndDrivenLog.Log("ScopeReplacementLedger_end", new { scope = _scope, depth });
        }
    }
}
