using System;
using System.Collections.Generic;

namespace Share.CommitKernel;

/// <summary>空观察者（未装配时不静默：计数由内核侧承担，本类只做占位实现）。</summary>
public sealed class NullCommitObserver : ICommitObserver
{
    /// <summary>单例。</summary>
    public static NullCommitObserver Instance { get; } = new();

    /// <inheritdoc />
    public void OnCommitted(CommitReceipt receipt)
    {
        // 无消费者：不做事（扇出计数与失败可见化由内核承担）。
    }
}

/// <summary>
/// 组合观察者：唯一扇出的实现载体。
/// <para>纪律：任一观察者抛异常 ⇒ 自吞 + 记入 <see cref="Failures"/> + 上报 <c>onFailure</c>，
/// 不得中断其余观察者，更不得回滚已提交（K5 / NoSilentOutlet）。</para>
/// </summary>
public sealed class CompositeCommitObserver : ICommitObserver
{
    private readonly ICommitObserver[] _observers;
    private readonly Action<Exception, CommitReceipt>? _onFailure;
    private readonly List<Exception> _failures = new();

    /// <param name="onFailure">可见化出口（null ⇒ 仅本地计数，由内核读 <see cref="FailureCount"/> 呈现）。</param>
    /// <param name="observers">观察者集合（null 项忽略）。</param>
    public CompositeCommitObserver(Action<Exception, CommitReceipt>? onFailure, params ICommitObserver[] observers)
    {
        _onFailure = onFailure;
        _observers = observers ?? Array.Empty<ICommitObserver>();
    }

    /// <summary>观察者数量（判据：≥1，防「看似扇出、实则无人」）。</summary>
    public int Count => _observers.Length;

    /// <summary>失败次数（可见化计数）。</summary>
    public int FailureCount
    {
        get { lock (_failures) return _failures.Count; }
    }

    /// <summary>失败明细（只读快照）。</summary>
    public IReadOnlyList<Exception> Failures
    {
        get { lock (_failures) return _failures.ToArray(); }
    }

    /// <inheritdoc />
    public void OnCommitted(CommitReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        // Accepted/Rejected/Undecidable 不是提交：不得扇出（K5）。
        if (receipt.Outcome is not (CommitOutcome.Committed or CommitOutcome.Replayed)) return;

        foreach (var observer in _observers)
        {
            if (observer is null) continue;
            try
            {
                observer.OnCommitted(receipt);
            }
            catch (Exception ex)
            {
                lock (_failures) _failures.Add(ex);
                try
                {
                    _onFailure?.Invoke(ex, receipt);
                }
                catch (Exception)
                {
                    // 可见化出口自身失败：保留本地计数，禁二次抛出打断扇出。
                }
            }
        }
    }
}
