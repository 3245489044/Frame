using System;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>周期评估并仅在变化时回调的监视器：封装取消、异常记录与 2 秒优雅停止。</summary>
public sealed class PeriodicChangeMonitor<T> : IDisposable, IAsyncDisposable where T : class
{
    private readonly TimeSpan _interval;
    private readonly Func<CancellationToken, Task<T>> _evaluate;
    private readonly Func<T, bool> _shouldEmitInitial;
    private readonly Func<T, T, bool> _isChanged;
    private readonly Func<T, bool> _onChanged;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private T? _last;
    private Task? _loop;
    private int _changeCount;
    private bool _disposed;

    public PeriodicChangeMonitor(
        TimeSpan interval,
        Func<CancellationToken, Task<T>> evaluate,
        Func<T, bool> shouldEmitInitial,
        Func<T, T, bool> isChanged,
        Func<T, bool> onChanged)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        _interval = interval;
        _evaluate = evaluate ?? throw new ArgumentNullException(nameof(evaluate));
        _shouldEmitInitial = shouldEmitInitial ?? throw new ArgumentNullException(nameof(shouldEmitInitial));
        _isChanged = isChanged ?? throw new ArgumentNullException(nameof(isChanged));
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
    }

    public string? LastError { get; private set; }

    public int ChangeCount => Volatile.Read(ref _changeCount);

    public T? LastValue
    {
        get { lock (_gate) return _last; }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _loop is not null) return;
            _loop = Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
                await EvaluateOnceAsync(_cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ":" + ex.Message;
        }
    }

    public T EvaluateOnce() => EvaluateOnceAsync(CancellationToken.None).GetAwaiter().GetResult();

    public async Task<T> EvaluateOnceAsync(CancellationToken cancellationToken = default)
    {
        var value = await _evaluate(cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            var changed = _last is null ? _shouldEmitInitial(value) : _isChanged(_last, value);
            if (changed && _onChanged(value))
            {
                _last = value;
                Interlocked.Increment(ref _changeCount);
            }
        }
        return value;
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            loop = _loop;
        }
        try { _cts.Cancel(); } catch { }
        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }
        _cts.Dispose();
    }
}
