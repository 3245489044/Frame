#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using FrontEndDriven.Diagnostics;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 载体活动期 16ms 时钟（**只在有拖拽或有飞行时运行**）。
/// <para>纪律：活动源集合为空 ⇒ 立即停表并释放 <see cref="System.Windows.Forms.Timer"/>；空闲期零 tick、零定时器。</para>
/// <para>本类只负责「时间」与「分发点」：每 tick 触发一次 <see cref="Tick"/>，物理求解器/飞行层各自订阅推进；
/// 本类不做积分、不做布局、不做绘制。</para>
/// <para>引用计数按 <c>source</c> 名称（如 <c>pointer-drag</c>、<c>card-flight</c>）：同一源重复 Acquire 幂等，Release 必须成对。</para>
/// </summary>
internal static class CarrierActivityClock
{
    /// <summary>16ms 一拍（≈62.5Hz；WinForms Timer 实际量化约 15.6ms）。</summary>
    internal const int IntervalMs = 16;

    private static readonly object Gate = new();
    private static readonly HashSet<string> Sources = new(StringComparer.Ordinal);

    private static System.Windows.Forms.Timer? _timer;
    private static long _ticks;
    private static long _starts;
    private static long _stops;
    private static long _lastStartMs;
    private static long _lastTickMs;
    private static string _lastReason = "idle";
    private static int _uiThreadId;

    /// <summary>每拍推进回调（UI 线程；参数 = 本时钟累计 tick 序号，从 1 开始）。</summary>
    internal static event Action<long>? Tick;

    /// <summary>是否处于活动期（有任一活动源）。</summary>
    internal static bool IsActive
    {
        get
        {
            lock (Gate) return Sources.Count > 0;
        }
    }

    /// <summary>累计 tick 数（诊断/验收：空闲 5s 期间该值不得增长）。</summary>
    internal static long TickCount => System.Threading.Interlocked.Read(ref _ticks);

    /// <summary>起表次数（活动源 0→1 的边沿）。</summary>
    internal static long StartCount => System.Threading.Interlocked.Read(ref _starts);

    /// <summary>停表次数（活动源 1→0 的边沿）。</summary>
    internal static long StopCount => System.Threading.Interlocked.Read(ref _stops);

    /// <summary>最近一次停表原因（诊断）。</summary>
    internal static string LastStopReason
    {
        get
        {
            lock (Gate) return _lastReason;
        }
    }

    /// <summary>当前活动源快照（诊断）。</summary>
    internal static string[] ActiveSources
    {
        get
        {
            lock (Gate) return Sources.ToArray();
        }
    }

    /// <summary>登记一个活动源；0→1 时起表。必须在含消息循环的 UI 线程调用。</summary>
    internal static void Acquire(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return;

        lock (Gate)
        {
            if (!Sources.Add(source)) return;
            if (Sources.Count != 1) return;

            _uiThreadId = Environment.CurrentManagedThreadId;
            _lastStartMs = Environment.TickCount64;
            _lastReason = "running";
            // 每次活动期新建：停表时直接 Dispose，保证空闲期进程内没有存活的时钟对象。
            var timer = new System.Windows.Forms.Timer { Interval = IntervalMs };
            timer.Tick += OnTick;
            _timer = timer;
            timer.Start();
            System.Threading.Interlocked.Increment(ref _starts);

            FrontEndDrivenLog.Log("ui.activity_clock.start", new
            {
                source,
                intervalMs = IntervalMs,
                uiThread = _uiThreadId,
                messageLoop = System.Windows.Forms.Application.MessageLoop,
            });
        }
    }

    /// <summary>注销一个活动源；1→0 时停表并 Dispose（空闲不再有任何 tick）。</summary>
    internal static void Release(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return;

        string[]? remaining = null;
        long ticks = 0;
        long elapsed = 0;
        string reason;

        lock (Gate)
        {
            if (!Sources.Remove(source)) return;
            if (Sources.Count != 0) return;

            reason = "no-active-source";
            _lastReason = reason;
            StopTimerLocked();
            ticks = System.Threading.Interlocked.Read(ref _ticks);
            elapsed = Environment.TickCount64 - _lastStartMs;
            System.Threading.Interlocked.Increment(ref _stops);
            remaining = Sources.ToArray();
        }

        FrontEndDrivenLog.Log("ui.activity_clock.stop", new
        {
            source,
            reason,
            ticks,
            elapsedMs = elapsed,
            activeSources = remaining,
        });
    }

    /// <summary>强制停表（窗口销毁/装配拆除；清空全部活动源）。</summary>
    internal static void Stop(string reason)
    {
        long ticks;
        long elapsed;
        int cleared;
        lock (Gate)
        {
            cleared = Sources.Count;
            if (cleared == 0 && _timer is null) return;
            Sources.Clear();
            _lastReason = reason;
            StopTimerLocked();
            ticks = System.Threading.Interlocked.Read(ref _ticks);
            elapsed = Environment.TickCount64 - _lastStartMs;
            System.Threading.Interlocked.Increment(ref _stops);
        }

        FrontEndDrivenLog.Log("ui.activity_clock.stop", new
        {
            source = "*",
            reason,
            cleared,
            ticks,
            elapsedMs = elapsed,
        });
    }

    /// <summary>测试用：清零计数（不动活动源）。</summary>
    internal static void ResetCountersForTest()
    {
        System.Threading.Interlocked.Exchange(ref _ticks, 0);
        System.Threading.Interlocked.Exchange(ref _starts, 0);
        System.Threading.Interlocked.Exchange(ref _stops, 0);
    }

    private static void StopTimerLocked()
    {
        var timer = _timer;
        _timer = null;
        if (timer is null) return;
        timer.Stop();
        timer.Tick -= OnTick;
        timer.Dispose();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        var tick = System.Threading.Interlocked.Increment(ref _ticks);
        _lastTickMs = Environment.TickCount64;

        // 分发点：订阅方（物理/飞行）各自推进；单订阅方异常不得打断时钟与其他订阅方。
        var handlers = Tick;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<long>)handler)(tick);
            }
            catch (Exception ex)
            {
                FrontEndDrivenLog.Log("ui.activity_clock.tick_failed", new
                {
                    tick,
                    error = ex.GetType().Name + ":" + ex.Message,
                });
            }
        }
    }

    /// <summary>最近一拍时刻（诊断；0 = 从未 tick）。</summary>
    internal static long LastTickMs => _lastTickMs;

    /// <summary>活动期是否仍持有窗口引用（诊断提示：本类不持有控件）。</summary>
    internal static int UiThreadId
    {
        get
        {
            lock (Gate) return _uiThreadId;
        }
    }
}
