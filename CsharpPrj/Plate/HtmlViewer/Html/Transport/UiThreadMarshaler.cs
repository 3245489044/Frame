#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;

namespace UiBackend.Html;

/// <summary>
/// UI 线程封送器——把「线程亲和封送」从控件方法体收敛为单一组件：
/// ① 句柄已创建 → 以 <see cref="IUiThreadAffine.InvokeRequired"/> 判定（句柄在则该判据精确）：同线程直执行 / 跨线程 InvokeOnUiAsync；
/// ② 句柄未创建且仍在控件创建线程 → 直执行（该线程将成为句柄所属线程）；
/// ③ 句柄未创建且跨线程 → 等 <see cref="IUiThreadAffine.HandleCreated"/> 后在句柄线程执行（5s 超时）。
/// <para>判据不得依赖 <c>InvokeRequired</c> 的句柄前取值（WinForms 在该态恒返回 false），也不得回退任意
/// <c>SynchronizationContext</c>（捕获的上下文未必是 UI 线程上下文，会把动作投递到线程池 ⇒ WebView2 跨线程异常）。</para>
/// <para>不持有控件/WebView2 语义；构造须在控件创建线程（记录该线程 id 以覆盖句柄前同线程调用）。</para>
/// </summary>
public sealed class UiThreadMarshaler
{
    /// <summary>基础封送等待预算（毫秒，默认 5s，对齐 UiDispatcherCore 语义）；环境变量 <c>UI_MARSHAL_TIMEOUT_MS</c> 可覆盖。</summary>
    private static readonly int BaseTimeoutMs = ResolveBaseTimeoutMs();

    /// <summary>
    /// 动态封送预算：<c>max(基础预算, Host 提供的 UI 阻塞提示)</c>。
    /// <para>Host 侧（引擎启动推进中）按「实测最长单阶段 UI 占用 + 2s」给出 5s~30s 的提示，空闲为 0；
    /// 固定 5s 会让 <c>d3d11-device</c>（实测 6797ms）这类单阶段长阻塞必然触发超时。</para>
    /// </summary>
    public static int TimeoutMs => Math.Max(BaseTimeoutMs, BudgetHintMs);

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

    private static int ResolveBaseTimeoutMs()
        => int.TryParse(Environment.GetEnvironmentVariable("UI_MARSHAL_TIMEOUT_MS"), out var ms) && ms > 0
            ? ms
            : 5000;

    private static TimeoutException Timeout(string stage)
    {
        Diagnostics?.Invoke("UiThreadMarshaler_timeout", new
        {
            stage,
            budgetMs = TimeoutMs,
            lastQueueWaitMs = LastQueueWaitMs,
            peakQueueWaitMs = Interlocked.Read(ref _peakQueueWaitMs),
            note = "UI 泵可能被同步阻塞（如引擎设备初始化/DeviceInitStage），或控件句柄从未创建"
        });
        return new TimeoutException($"UI 线程封送等待超时（{TimeoutMs}ms，{stage}）：UI 泵可能被同步阻塞，或控件句柄从未创建。");
    }

    private readonly IUiThreadAffine _host;
    private readonly int _uiThreadId;

    // 封送排队探针（单源只读）：调用 → action 真正开始执行的等待时长。用于区分「UI 线程被占」与「V8 执行慢」。
    private static long _lastQueueWaitMs;
    private static long _peakQueueWaitMs;

    public UiThreadMarshaler(IUiThreadAffine host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _uiThreadId = Environment.CurrentManagedThreadId;
    }

    /// <summary>最近一次封送排队时长（毫秒）。</summary>
    public static long LastQueueWaitMs => Interlocked.Read(ref _lastQueueWaitMs);

    /// <summary>取走并清零峰值封送排队时长（毫秒）：调用方按「一次写回」为窗口统计。</summary>
    public static long TakePeakQueueWaitMs() => Interlocked.Exchange(ref _peakQueueWaitMs, 0);

    /// <summary>UI 线程封送执行（无返回值）：句柄亲和判据见类型注释。</summary>
    public async Task RunAsync(Func<CancellationToken, ValueTask> action, CancellationToken ct)
    {
        var started = Environment.TickCount64;
        if (_host.IsHandleCreated)
        {
            if (!_host.InvokeRequired)
            {
                await action(ct).ConfigureAwait(false);
                return;
            }

            await _host.InvokeOnUiAsync(c => { MarkQueueWait(started); return action(c); }, ct).ConfigureAwait(false);
            return;
        }

        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            // 句柄前且仍在控件创建线程：该线程将成为句柄所属线程，直接执行安全。
            await action(ct).ConfigureAwait(false);
            return;
        }

        await RunWhenHandleReadyAsync(started, action, ct).ConfigureAwait(false);
    }

    /// <summary>UI 线程封送执行（带返回值）：句柄亲和判据见类型注释。</summary>
    public async Task<T> RunAsync<T>(Func<CancellationToken, ValueTask<T>> action, CancellationToken ct)
    {
        var started = Environment.TickCount64;
        if (_host.IsHandleCreated)
        {
            if (!_host.InvokeRequired)
                return await action(ct).ConfigureAwait(false);

            return await _host.InvokeOnUiAsync(c => { MarkQueueWait(started); return action(c); }, ct).ConfigureAwait(false);
        }

        if (Environment.CurrentManagedThreadId == _uiThreadId)
            return await action(ct).ConfigureAwait(false);

        return await RunWhenHandleReadyAsync(started, action, ct).ConfigureAwait(false);
    }

    /// <summary>句柄未创建且跨线程：等 <see cref="IUiThreadAffine.HandleCreated"/> 后在句柄所属线程执行（带 5s 超时）。</summary>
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

        return RaceWithTimeoutAsync(tcs.Task, "控件句柄创建");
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

        return RaceWithTimeoutAsync(tcs.Task, "控件句柄创建");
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

    private static async Task RaceWithTimeoutAsync(Task task, string stage)
    {
        var completed = await Task.WhenAny(task, Task.Delay(TimeoutMs)).ConfigureAwait(false);
        if (completed != task)
            throw Timeout(stage);
        await task.ConfigureAwait(false);
    }

    private static async Task<T> RaceWithTimeoutAsync<T>(Task<T> task, string stage)
    {
        var completed = await Task.WhenAny(task, Task.Delay(TimeoutMs)).ConfigureAwait(false);
        if (completed != task)
            throw Timeout(stage);
        return await task.ConfigureAwait(false);
    }
}
