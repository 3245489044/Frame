using System;
using System.Threading;

namespace Modules.Frameworks.SurfaceEffectivePlan;

/// <summary>
/// 单写者发布、多读者原子读取的快照单元。发布前必须完整构造值；
/// 已发布实例不会被修改，读者一次持有整个 <see cref="SurfaceSnapshot{T}"/>。
/// </summary>
public sealed class AtomicSnapshot<T>
{
    private SurfaceSnapshot<T>? _current;
    private long _revision;
    private readonly object _publishGate = new();

    public AtomicSnapshot()
    {
    }

    /// <summary>以 revision 0 建立初始值；用于需要保留“尚未发布”代次语义的进程基线。</summary>
    public AtomicSnapshot(T initialValue)
    {
        ArgumentNullException.ThrowIfNull(initialValue);
        _current = new SurfaceSnapshot<T>(0, null, initialValue);
    }

    public SurfaceSnapshot<T>? Current => Volatile.Read(ref _current);

    // 代次从当前信封读取，避免“计数已 +1、引用尚未发布”的窗口暴露新代次配旧值。
    public long Revision => Volatile.Read(ref _current)?.Revision ?? 0;

    public SurfaceSnapshot<T> Publish(T value, string? fingerprint = null)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_publishGate)
        {
            var revision = ++_revision;
            var snapshot = new SurfaceSnapshot<T>(revision, fingerprint, value);
            Volatile.Write(ref _current, snapshot);
            return snapshot;
        }
    }

    /// <summary>读取一次；未发布时返回 null，不构造伪造默认值。</summary>
    public SurfaceSnapshot<T>? Read() => Current;
}
