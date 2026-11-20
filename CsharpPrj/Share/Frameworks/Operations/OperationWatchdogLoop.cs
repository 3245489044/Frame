namespace Share.Frameworks.Operations;

/// <summary>
/// 停滞扫描的**唯一周期实现**（B3）：Agent / FileDriven 两个宿主共用，禁各写一份 Timer。
/// <para>只在 <see cref="OperationHost.Enabled"/> 时启动（Off ⇒ 不产空转）；扫描异常经回调可见化，
/// 不吞（对齐 AX.NoSilentOutlet 的 D 档）。</para>
/// </summary>
public sealed class OperationWatchdogLoop : IDisposable
{
    private readonly Timer _timer;
    private int _disposed;

    private OperationWatchdogLoop(OperationHost host, TimeSpan period, Action<Exception>? onError)
    {
        _timer = new Timer(
            _ =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                try
                {
                    host.ScanStalls();
                }
                catch (Exception ex)
                {
                    onError?.Invoke(ex);
                }
            },
            state: null,
            dueTime: period,
            period: period);
    }

    /// <summary>启动扫描循环；Host 未接管（Off）⇒ 返回 null（不为空集起定时器）。</summary>
    public static OperationWatchdogLoop? Start(
        OperationHost host, TimeSpan? period = null, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!host.Enabled) return null;

        var interval = period ?? TimeSpan.FromSeconds(1);
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(period), "扫描周期必须为正。");
        return new OperationWatchdogLoop(host, interval, onError);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _timer.Dispose();
    }
}
