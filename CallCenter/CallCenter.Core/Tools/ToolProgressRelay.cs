using System;
using System.Threading;

namespace CallCenter.Core.Tools;

/// <summary>
/// 同步进度中转（平台层中立件）——把调用方给定的进度接收器包装为 <see cref="IProgress{T}"/>。
/// <para>
/// 纪律：① 同步调用（不用 <see cref="Progress{T}"/>，避免把阶段序交给 SynchronizationContext 异步投递）；
/// ② 接收器抛异常不阻断业务调用，但必须可见化（计入 <see cref="ToolProgressDiagnostics.SinkFailureCount"/>，
/// 禁静默吞掉 = AX.NoSilentOutlet）。
/// </para>
/// </summary>
/// <typeparam name="T">进度值类型。</typeparam>
public sealed class ToolProgressRelay<T> : IProgress<T>
{
    private readonly Action<T> _sink;

    /// <param name="sink">同步接收器（禁 null）。</param>
    public ToolProgressRelay(Action<T> sink)
        => _sink = sink ?? throw new ArgumentNullException(nameof(sink));

    /// <inheritdoc />
    public void Report(T value)
    {
        try
        {
            _sink(value);
        }
        catch (Exception)
        {
            // 进度是证据面，不得因接收器故障中断调用；失败计入可见计数。
            ToolProgressDiagnostics.SinkFailure();
        }
    }
}

/// <summary>进度中转的可见计数（进程内；供诊断/用例复算）。</summary>
public static class ToolProgressDiagnostics
{
    private static long _sinkFailures;

    /// <summary>进度接收器抛异常次数（单调增；&gt;0 即须排查，不静默）。</summary>
    public static long SinkFailureCount => Interlocked.Read(ref _sinkFailures);

    /// <summary>记一次接收器失败（唯一写点 = <see cref="ToolProgressRelay{T}.Report"/>）。</summary>
    public static void SinkFailure() => Interlocked.Increment(ref _sinkFailures);

    /// <summary>清零（测试隔离）。</summary>
    public static void Reset() => Interlocked.Exchange(ref _sinkFailures, 0);
}
