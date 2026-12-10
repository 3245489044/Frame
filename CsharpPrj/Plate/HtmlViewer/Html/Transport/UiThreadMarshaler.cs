#nullable enable

using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading;

namespace UiBackend.Html;

/// <summary>
/// UI 线程封送器——把「线程亲和封送」从控件方法体收敛为单一组件：
/// ① 句柄已创建 → 以 <see cref="IUiThreadAffine.InvokeRequired"/> 判定（句柄在则该判据精确）：同线程直执行 / 跨线程 InvokeOnUiAsync；
/// ② 句柄未创建且仍在控件创建线程 → 直执行（该线程将成为句柄所属线程）；
/// ③ 句柄未创建且跨线程 → 等 <see cref="IUiThreadAffine.HandleCreated"/> 后在句柄线程执行。
/// <para>三条路径共用同一 <see cref="MarshalBound"/> 与唯一等待执行体 <see cref="BoundedWait"/>：
/// 到放弃上界抛 <see cref="TimeoutException"/>（委托可能仍在 UI 队列，≠ 已执行）。</para>
/// <para>判据不得依赖 <c>InvokeRequired</c> 的句柄前取值（WinForms 在该态恒返回 false），也不得回退任意
/// <c>SynchronizationContext</c>（捕获的上下文未必是 UI 线程上下文，会把动作投递到线程池 ⇒ WebView2 跨线程异常）。</para>
/// <para>不持有控件/WebView2 语义；构造须在控件创建线程（记录该线程 id 以覆盖句柄前同线程调用）。</para>
/// </summary>
public sealed class UiThreadMarshaler
{
    /// <summary>封送告警节拍（毫秒，唯一来源 = <see cref="UiTimeouts.MarshalWarn"/>）。</summary>
    public static int MarshalWarnAfterMs => (int)UiTimeouts.MarshalWarn.TotalMilliseconds;

    /// <summary>放弃上界（毫秒，唯一来源 = <see cref="UiTimeouts.MarshalGiveUp"/>）：10s 覆盖实测最长合法 UI 阻塞（8141ms），Host 提示更大时按 <see cref="BudgetHintMs"/> 上抬。</summary>
    public static int MarshalGiveUpMs => (int)UiTimeouts.MarshalGiveUp.TotalMilliseconds;

    /// <summary>同步封送统一上界：句柄创建前后、同步/异步等待共用同一份声明，不再一处分档一处无界。</summary>
    public static WaitBound MarshalBound
        => WaitBound.Bounded("ui.marshal", Math.Max(MarshalGiveUpMs, BudgetHintMs), MarshalWarnAfterMs);

    /// <summary>本次生效的放弃上界（毫秒）：日志/归因从同一声明派生，不旁取常量。</summary>
    public static int MarshalGiveUpAfterMs => MarshalBound.GiveUpAfterMs;

    /// <summary>Host 提供的 UI 阻塞预算提示（毫秒；0 = 空闲/未装配）。口径唯一来源，不在此另立判据。</summary>
    public static Func<int>? BudgetHintProvider { get; set; }

    /// <summary>封送超时诊断汇（宿主装配）：未装配时仍抛异常（不静默），装配后落统一日志键 <c>UiThreadMarshaler_timeout</c>。</summary>
    public static Action<string, object?>? Diagnostics { get; set; }

    private static readonly string? HostBudgetHintPropertyName = "UiBlockBudgetHintMs";

    private static int _hostBudgetDiscovery = -1; // -1 未发现（可重探） / 1 已发现
    private static long _hostBudgetNextProbeTick;
    private static object? _hostBudgetOwner;
    private static System.Reflection.PropertyInfo? _hostBudgetProperty;

    /// <summary>
    /// 读取 Host 的 UI 阻塞预算提示：优先显式装配的 <see cref="BudgetHintProvider"/>；
    /// 否则从已加载程序集发现 <c>GameEditor.Host.EngineHost.Instance.UiBlockBudgetHintMs</c>
    /// （Plate 层不引用 Engine.Host，避免反向依赖；发现失败 ⇒ 0，用基础预算）。
    /// </summary>
    public static int BudgetHintMs
    {
        get
        {
            var provider = BudgetHintProvider;
            if (provider is not null)
            {
                try { return Math.Max(0, provider()); }
                catch { return 0; }
            }

            return DiscoverHostBudgetHint();
        }
    }

    private static int DiscoverHostBudgetHint()
    {
        try
        {
            if (Volatile.Read(ref _hostBudgetDiscovery) != 1)
            {
                // Host 程序集可能晚于首次封送才装载（配置驱动）：未发现时每 2s 才重探，避免热路径反复程序集解析。
                var now = Environment.TickCount64;
                if (now < Interlocked.Read(ref _hostBudgetNextProbeTick)) return 0;

                var type = Type.GetType("GameEditor.Host.EngineHost, GameEditor.Host", throwOnError: false);
                var instance = type?.GetProperty("Instance", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null);
                if (instance is not null)
                {
                    _hostBudgetProperty = type!.GetProperty(HostBudgetHintPropertyName!, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    _hostBudgetOwner = instance;
                }

                if (_hostBudgetProperty is not null)
                {
                    Volatile.Write(ref _hostBudgetDiscovery, 1);
                }
                else
                {
                    Interlocked.Exchange(ref _hostBudgetNextProbeTick, now + 2000);
                    return 0;
                }
            }

            return _hostBudgetProperty!.GetValue(_hostBudgetOwner) is int ms ? Math.Max(0, ms) : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static TimeoutException Timeout(
        string stage, in WaitBound bound, TimeSpan elapsed, IUiThreadAffine? host = null, int uiThreadId = 0)
    {
        var elapsedMs = (int)Math.Min(int.MaxValue, (long)elapsed.TotalMilliseconds);
        // 归因事实：超时后「UI 泵阻塞」与「句柄从未创建」不得二选一猜测——把判据本身落盘。
        var handleCreated = host?.IsHandleCreated;
        var hostType = host?.GetType().Name;
        Diagnostics?.Invoke("UiThreadMarshaler_timeout", new
        {
            stage,
            bound = bound.Label,
            giveUpAfterMs = bound.GiveUpAfterMs,
            elapsedMs,
            abandoned = true,
            handleCreated,
            hostType,
            uiThreadId,
            currentThreadId = Environment.CurrentManagedThreadId,
            lastQueueWaitMs = LastQueueWaitMs,
            peakQueueWaitMs = Interlocked.Read(ref _peakQueueWaitMs),
            note = "到放弃上界：handleCreated=false ⇒ 控件句柄从未创建（等待侧无事件可等）；"
                 + "handleCreated=true ⇒ UI 泵被同步阻塞（委托可能仍在队列）。"
        });
        return new TimeoutException(
            $"{bound.Label} 封送等待超时（{bound.GiveUpAfterMs}ms，{stage}，已等 {elapsedMs}ms；"
            + $"handleCreated={handleCreated}，host={hostType ?? "absent"}，uiThread={uiThreadId}）："
            + (handleCreated == false
                ? "控件句柄从未创建（非 UI 泵阻塞）。"
                : "UI 泵可能被同步阻塞。"));
    }

    private readonly IUiThreadAffine _host;
    private readonly int _uiThreadId;
    private readonly ThreadAffinity _affinity;

    // 封送排队探针（单源只读）：调用 → action 真正开始执行的等待时长。用于区分「UI 线程被占」与「V8 执行慢」。
    private static long _lastQueueWaitMs;
    private static long _peakQueueWaitMs;

    public UiThreadMarshaler(IUiThreadAffine host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _uiThreadId = Environment.CurrentManagedThreadId;

        // 亲和声明：三类判据收敛为一份（ThreadAffinityJudge）。
        // ① 句柄已创建 ⇒ 精确探针 `!InvokeRequired`（权威）；
        // ② 句柄未建 ⇒ 回退到构造点线程 id（旧实现里同一判据的分支，此处显式声明为回退证据）。
        _affinity = ThreadAffinity.ForProbe(
            nameof(UiThreadMarshaler),
            probe: () => !_host.InvokeRequired,
            probeAuthoritative: () => _host.IsHandleCreated,
            fallbackThreadId: _uiThreadId);
    }

    /// <summary>最近一次封送排队时长（毫秒）。</summary>
    public static long LastQueueWaitMs => Interlocked.Read(ref _lastQueueWaitMs);

    /// <summary>取走并清零峰值封送排队时长（毫秒）：调用方按「一次写回」为窗口统计。</summary>
    public static long TakePeakQueueWaitMs() => Interlocked.Exchange(ref _peakQueueWaitMs, 0);

    /// <summary>UI 线程封送执行（无返回值）：句柄亲和判据见类型注释。</summary>
    public async Task RunAsync(Func<CancellationToken, ValueTask> action, CancellationToken ct)
    {
        var started = Environment.TickCount64;

        // 判据唯一实现：句柄已建 ⇒ 精确探针；句柄未建 ⇒ 回退构造线程 id。
        if (_affinity.IsOnTargetThread)
        {
            await action(ct).ConfigureAwait(false);
            return;
        }

        if (_host.IsHandleCreated)
        {
            await AwaitMarshalAsync(
                _host.InvokeOnUiAsync(c => { MarkQueueWait(started); return action(c); }, ct),
                "控件句柄已创建", started, ct, _host, _uiThreadId).ConfigureAwait(false);
            return;
        }

        await RunWhenHandleReadyAsync(started, action, ct).ConfigureAwait(false);
    }

    /// <summary>UI 线程封送执行（带返回值）：句柄亲和判据见类型注释。</summary>
    public async Task<T> RunAsync<T>(Func<CancellationToken, ValueTask<T>> action, CancellationToken ct)
    {
        var started = Environment.TickCount64;

        if (_affinity.IsOnTargetThread)
            return await action(ct).ConfigureAwait(false);

        if (_host.IsHandleCreated)
        {
            return await AwaitMarshalAsync(
                _host.InvokeOnUiAsync(c => { MarkQueueWait(started); return action(c); }, ct),
                "控件句柄已创建", started, ct, _host, _uiThreadId).ConfigureAwait(false);
        }

        return await RunWhenHandleReadyAsync(started, action, ct).ConfigureAwait(false);
    }

    /// <summary>句柄未创建且跨线程：等 <see cref="IUiThreadAffine.HandleCreated"/> 后在句柄所属线程执行（同一 <see cref="MarshalBound"/>）。</summary>
    private Task RunWhenHandleReadyAsync(long started, Func<CancellationToken, ValueTask> action, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCreated(object? sender, EventArgs e)
        {
            _host.HandleCreated -= OnCreated;
            _ = ExecutePendingAsync(started, action, tcs, ct);
        }

        _host.HandleCreated += OnCreated;
        // 订阅与判据之间的竞态：订阅时句柄已创建 ⇒ 立即改走封送（HandleCreated 不会再来）。
        if (_host.IsHandleCreated)
        {
            _host.HandleCreated -= OnCreated;
            _ = ExecutePendingAsync(started, action, tcs, ct);
        }

        return AwaitMarshalAsync(tcs.Task, "控件句柄创建", started, ct, _host, _uiThreadId);
    }

    /// <summary>句柄未创建且跨线程（带返回值）：延后到句柄所属线程执行。</summary>
    private Task<T> RunWhenHandleReadyAsync<T>(long started, Func<CancellationToken, ValueTask<T>> action, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCreated(object? sender, EventArgs e)
        {
            _host.HandleCreated -= OnCreated;
            _ = ExecutePendingAsync(started, action, tcs, ct);
        }

        _host.HandleCreated += OnCreated;
        if (_host.IsHandleCreated)
        {
            _host.HandleCreated -= OnCreated;
            _ = ExecutePendingAsync(started, action, tcs, ct);
        }

        return AwaitMarshalAsync(tcs.Task, "控件句柄创建", started, ct, _host, _uiThreadId);
    }

    private async Task ExecutePendingAsync(
        long started, Func<CancellationToken, ValueTask> action, TaskCompletionSource tcs, CancellationToken ct)
    {
        try
        {
            MarkQueueWait(started);
            await action(ct).ConfigureAwait(false);
            tcs.TrySetResult();
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
    }

    private async Task ExecutePendingAsync<T>(
        long started, Func<CancellationToken, ValueTask<T>> action, TaskCompletionSource<T> tcs, CancellationToken ct)
    {
        try
        {
            MarkQueueWait(started);
            tcs.TrySetResult(await action(ct).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
    }

    /// <summary>记录封送排队时长（调用 → 真正执行），并维护峰值。</summary>
    private static void MarkQueueWait(long started)
    {
        var wait = Environment.TickCount64 - started;
        Interlocked.Exchange(ref _lastQueueWaitMs, wait);
        long current;
        while (wait > (current = Interlocked.Read(ref _peakQueueWaitMs)))
        {
            if (Interlocked.CompareExchange(ref _peakQueueWaitMs, wait, current) == current) break;
        }
    }

    /// <summary>有界等待封送完成（唯一等待执行体 = <see cref="BoundedWait.AwaitAsync"/>）：放弃/取消/失败按形态显式外抛。</summary>
    private static async Task AwaitMarshalAsync(
        Task task, string stage, long started, CancellationToken ct,
        IUiThreadAffine? host = null, int uiThreadId = 0)
    {
        var bound = MarshalBound;
        var result = await BoundedWait.AwaitAsync(Wrap(task), bound, ct).ConfigureAwait(false);
        ThrowIfNotCompleted(result, bound, stage, started, ct, host, uiThreadId);
    }

    /// <summary>有界等待封送完成（带返回值）。</summary>
    private static async Task<T> AwaitMarshalAsync<T>(
        Task<T> task, string stage, long started, CancellationToken ct,
        IUiThreadAffine? host = null, int uiThreadId = 0)
    {
        var bound = MarshalBound;
        var result = await BoundedWait.AwaitAsync(task, bound, ct).ConfigureAwait(false);
        ThrowIfNotCompleted(result, bound, stage, started, ct, host, uiThreadId);
        return result.Value!;
    }

    /// <summary>非 Completed 一律显式外抛：放弃记排队时长后抛超时，取消带调用方令牌，失败按原异常形态回抛。</summary>
    private static void ThrowIfNotCompleted<T>(
        in TimeoutResult<T> result, in WaitBound bound, string stage, long started, CancellationToken ct,
        IUiThreadAffine? host = null, int uiThreadId = 0)
    {
        switch (result.Outcome)
        {
            case TimeoutOutcome.Completed:
                return;
            case TimeoutOutcome.Cancelled:
                throw ct.IsCancellationRequested
                    ? new OperationCanceledException(ct)
                    : new OperationCanceledException($"{bound.Label} 封送被取消（{stage}）");
            case TimeoutOutcome.Abandoned:
                MarkQueueWait(started);
                throw Timeout(stage, bound, result.Elapsed, host, uiThreadId);
            default:
                ExceptionDispatchInfo.Capture(result.Error ?? new InvalidOperationException($"{bound.Label} 封送失败（{stage}）")).Throw();
                break;
        }
    }

    private static async Task<bool> Wrap(Task task)
    {
        await task.ConfigureAwait(false);
        return true;
    }
}
