#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Modules.Frameworks.LayoutKernel.Runtime;

/// <summary>
/// 投影期账本：投影重入计数 + 被抑制信号（deferred）+ 抑制期内真实变化计数。
/// <para>deferred 只记 scope，判定仍在投影结束后用最新快照 vs 已提交缓存完成（单一门控）；
/// suppressed 与 deferred 的区别是补发时**绕过值差门控**。</para>
/// </summary>
public sealed class LayoutProjectionWindow
{
    private readonly ConcurrentDictionary<string, byte> _deferred = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _suppressed = new(StringComparer.OrdinalIgnoreCase);

    private int _suppressedChanges;
    private int _projecting;
    private static int s_projecting;

    /// <summary>实例级：本回路是否处于投影窗口。</summary>
    public bool IsProjecting => Volatile.Read(ref _projecting) != 0;

    /// <summary>进程级只读判据：刷新侧据此区分「布局自写回声」与「外部真实变更」。</summary>
    public static bool IsProjectingProcessWide => Volatile.Read(ref s_projecting) > 0;

    public bool HasDeferred => !_deferred.IsEmpty;

    /// <summary>待消费的投影期抑制信号数。</summary>
    public int DeferredCount => _deferred.Count;

    public void Enter()
    {
        Interlocked.Increment(ref _projecting);
        Interlocked.Increment(ref s_projecting);
    }

    public void Exit()
    {
        Interlocked.Decrement(ref _projecting);
        Interlocked.Decrement(ref s_projecting);
    }

    public void Defer(string scope) => _deferred[scope] = 0;

    public bool TryTakeDeferred(string scope) => _deferred.TryRemove(scope, out _);

    public IReadOnlyList<string> DeferredScopes => _deferred.Keys.ToArray();

    /// <summary>抑制期内发生真实几何变化：记账 scope 并累加计数（补发判据只看计数 &gt; 0）。</summary>
    public void MarkSuppressed(string scope)
    {
        _suppressed[scope] = 0;
        Interlocked.Increment(ref _suppressedChanges);
    }

    /// <summary>取出并清零抑制期真实变化计数。</summary>
    public int TakeSuppressedChanges() => Interlocked.Exchange(ref _suppressedChanges, 0);

    public bool TryTakeSuppressed(string scope) => _suppressed.TryRemove(scope, out _);

    public IReadOnlyList<string> SuppressedScopes => _suppressed.Keys.ToArray();

    /// <summary>销毁路径只清 deferred（与原实现一致：suppressed 账随补发自然清空）。</summary>
    public void Reset(string scope) => _deferred.TryRemove(scope, out _);

    public void Clear()
    {
        _deferred.Clear();
        _suppressed.Clear();
    }
}
