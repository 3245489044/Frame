#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace Modules.Frameworks.WorkIdentity;

/// <summary>
/// 工作租约：持有 <see cref="WorkKey"/> 与内核发号的单调代次。
/// <para>释放只表示「本次调用结束」，不回退代次（代次只进不退）。</para>
/// </summary>
public sealed class WorkLease : IDisposable
{
    private int _disposed;

    internal WorkLease(WorkKey key, long generation)
    {
        Key = key;
        Generation = generation;
    }

    /// <summary>租约对应的工作键。</summary>
    public WorkKey Key { get; }

    /// <summary>内核发号的代次（单调递增，调用方不可传入）。</summary>
    public long Generation { get; }

    /// <summary>是否已释放（诊断用）。</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>释放本次调用；幂等。</summary>
    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
}

/// <summary>工作身份权威：代次发号 + 准入判定。</summary>
public interface IWorkIdentityAuthority
{
    /// <summary>取租约并为该键发下一个代次（唯一发号点）。</summary>
    /// <param name="scope">作用域。</param>
    /// <param name="purpose">用途。</param>
    /// <param name="stage">阶段。</param>
    WorkLease Acquire(WorkScope scope, WorkPurpose purpose, string stage);

    /// <summary>取租约并为该键发下一个代次（键已由域适配器构造）。</summary>
    /// <param name="key">工作键。</param>
    WorkLease Acquire(in WorkKey key);

    /// <summary>按三元组准入：同键同代 ⇒ Duplicate；同键旧代 ⇒ Regression。</summary>
    /// <param name="key">工作键。</param>
    /// <param name="generation">拟提交代次。</param>
    WorkAdmission TryAdmit(in WorkKey key, long generation);

    /// <summary>该键当前最新代次（无记录 ⇒ 0）。</summary>
    /// <param name="key">工作键。</param>
    long GenerationOf(in WorkKey key);

    /// <summary>释放该键的代次记账（窗口关闭时调用；只清记录，不回退已发出的代次语义）。</summary>
    /// <param name="key">工作键。</param>
    void Forget(in WorkKey key);
}

/// <summary>
/// 工作身份权威实现（实例持有账本；零静态可变状态）。
/// <para>并发：发号与准入在同一把锁内，保证「同键只进不退」。</para>
/// </summary>
public sealed class WorkIdentityAuthority : IWorkIdentityAuthority
{
    private readonly object _gate = new();
    private readonly Dictionary<WorkKey, long> _latest = new();

    /// <inheritdoc />
    public WorkLease Acquire(WorkScope scope, WorkPurpose purpose, string stage)
        => Acquire(new WorkKey(scope, purpose, stage));

    /// <inheritdoc />
    public WorkLease Acquire(in WorkKey key)
    {
        lock (_gate)
        {
            var next = _latest.TryGetValue(key, out var last) ? last + 1 : 1;
            _latest[key] = next;
            return new WorkLease(key, next);
        }
    }

    /// <inheritdoc />
    public WorkAdmission TryAdmit(in WorkKey key, long generation)
    {
        if (generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generation), generation, "代次必须由内核发号（> 0）");
        }

        lock (_gate)
        {
            if (!_latest.TryGetValue(key, out var latest))
            {
                _latest[key] = generation;
                return WorkAdmission.Admitted;
            }

            if (generation < latest) return WorkAdmission.Regression;
            if (generation == latest) return WorkAdmission.Duplicate;

            _latest[key] = generation;
            return WorkAdmission.Admitted;
        }
    }

    /// <inheritdoc />
    public long GenerationOf(in WorkKey key)
    {
        lock (_gate)
        {
            return _latest.TryGetValue(key, out var latest) ? latest : 0;
        }
    }

    /// <inheritdoc />
    public void Forget(in WorkKey key)
    {
        lock (_gate)
        {
            _latest.Remove(key);
        }
    }
}
