#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.Frame.Capture;

/// <summary>
/// 代际退休队列（**域无关**）：发布新值后旧值不立即释放，保留若干代再 Dispose。
/// <para>
/// 为什么需要：产物是「源持有、读者借用」的；后台读者可能仍持有上一代（甚至上两代）的引用，
/// 立刻释放会让读者读到已释放资源。保留代数 = 读者最长借用窗口的静态上界。
/// </para>
/// <para>
/// 语义固定：<c>Push</c> 后队列长度 ≤ <see cref="Retention"/>，超出的**最老代**被释放并计入
/// <see cref="DisposedCount"/>（释放是出口，必须可计数，禁静默丢弃）。
/// </para>
/// <para>
/// 线程模型：内部加锁；<c>Dispose</c> 幂等。已释放后再 <c>Push</c> ⇒ 立即释放入参
/// （拆机阶段仍可能有人写入，抛异常会让清理路径半途而废）。
/// </para>
/// </summary>
/// <typeparam name="T">受管产物类型（所有权随队列转移）。</typeparam>
public sealed class RetirementQueue<T> : IDisposable where T : class
{
    private readonly object _gate = new();
    private readonly Queue<T> _retained = new();
    private readonly int _retention;
    private readonly Action<T> _release;

    private bool _disposed;

    /// <summary>按策略的退休代数构造。</summary>
    /// <param name="policy">采集策略（代数的唯一来源）。</param>
    /// <param name="release">释放动作（所有权转移给队列，由调用方给出释放语义）。</param>
    public RetirementQueue(CapturePassPolicy policy, Action<T> release)
        : this((policy ?? throw new ArgumentNullException(nameof(policy))).RetentionGenerations, release)
    {
    }

    /// <summary>按显式代数构造（代数 = 0 表示发布即释放上一代）。</summary>
    /// <param name="retentionGenerations">保留代数（≥0）。</param>
    /// <param name="release">释放动作（不得为 null：释放语义必须显式，禁内核猜测）。</param>
    public RetirementQueue(int retentionGenerations, Action<T> release)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(retentionGenerations);
        _retention = retentionGenerations;
        _release = release ?? throw new ArgumentNullException(nameof(release));
    }

    /// <summary>保留代数。</summary>
    public int Retention => _retention;

    /// <summary>当前仍在保留中的代数（≤ <see cref="Retention"/>）。</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _retained.Count;
        }
    }

    /// <summary>累计已释放数（代际到期 + 拆机清空）。</summary>
    public long DisposedCount { get; private set; }

    /// <summary>推入一代；超出保留代数的最老代被释放。</summary>
    /// <param name="value">新产物（所有权转移给队列；不得为 null）。</param>
    public void Push(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            if (_disposed)
            {
                Release(value);
                return;
            }

            _retained.Enqueue(value);
            while (_retained.Count > _retention)
            {
                Release(_retained.Dequeue());
            }
        }
    }

    /// <summary>释放全部保留项（队列仍可继续使用）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            while (_retained.Count > 0)
            {
                Release(_retained.Dequeue());
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            while (_retained.Count > 0)
            {
                Release(_retained.Dequeue());
            }
        }
    }

    private void Release(T value)
    {
        DisposedCount++;
        CapturePassLedger.Retire();
        _release(value);
    }
}
