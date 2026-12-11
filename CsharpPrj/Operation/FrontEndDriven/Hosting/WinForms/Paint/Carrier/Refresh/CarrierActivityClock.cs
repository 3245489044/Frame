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
/// <para>引用计数按 <c>source</c> 名称（如 <c>pointer-drag</c>、<c>card-flight</c>）：同一源重复 Acquire 增加引用，
/// 每次 Release 只释放一个引用，必须成对；<see cref="AcquireLease"/> 返回带代次身份的唯一 owner 租约。</para>
/// </summary>
internal static class CarrierActivityClock
{
    /// <summary>16ms 一拍（≈62.5Hz；WinForms Timer 实际量化约 15.6ms）。</summary>
    internal const int IntervalMs = 16;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> Sources = new(StringComparer.Ordinal);
    private static readonly Dictionary<long, (string Source, long Generation)> ActiveLeases = new();
    /// <summary>名称式引用持有的租约（<see cref="Acquire(string)"/> 压入、<see cref="Release(string)"/> 弹出，后进先出）。</summary>
    private static readonly Dictionary<string, List<Lease>> ManualLeases = new(StringComparer.Ordinal);
    private static long _leaseSequence;
    private static long _generation;

    /// <summary>唯一 owner 租约；重复 Dispose 幂等，且不能释放 Stop 后新一代的同名活动源。</summary>
    internal sealed class Lease : IDisposable
    {
        private readonly long _generation;
        private readonly long _token;
        private string? _source;
        private int _disposed;

        internal Lease(string source, long generation, long token)
        {
            _source = source;
            _generation = generation;
            _token = token;
        }

        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0) return;
            var source = System.Threading.Interlocked.Exchange(ref _source, null);
            if (source is not null) Release(source, _generation, _token);
        }
    }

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
            lock (Gate) return Sources.Values.Sum() > 0;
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
            lock (Gate) return Sources.Where(pair => pair.Value > 0).Select(pair => pair.Key).ToArray();
        }
    }

    /// <summary>
    /// 登记一个活动引用；同一 source 可重复 Acquire，每次 Release 抵消一个引用（**成对**）。
    /// <para>旧实现写作 <c>AcquireLease(source).Dispose()</c> —— 取得引用后立刻释放，净效果为 0：
    /// 拖拽期 <c>pointer-drag</c> / 飞行期 <c>card-flight</c> 的 <c>Acquire</c> 从未真正持有引用，
    /// 16ms 时钟在这些活动期**不会启动**（而 Release 仍在扣减）。本方法现在真正持有租约，
    /// 由 <see cref="Release(string)"/> 逐个弹出释放；引用计数仍只有一套实现（<see cref="AcquireLease"/> 的租约）。</para>
    /// </summary>
    internal static void Acquire(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        var lease = AcquireLease(source);
        lock (Gate)
        {
            if (!ManualLeases.TryGetValue(source, out var held))
            {
                held = new List<Lease>(1);
                ManualLeases[source] = held;
            }

            held.Add(lease);
        }
    }

    /// <summary>
    /// 取得带唯一 token 与代次身份的活动引用。调用方持有 lease，Dispose/Release 幂等。
    /// 无效 source 返回已释放的空 lease，不改变活动状态。
    /// </summary>
    internal static Lease AcquireLease(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return new Lease(string.Empty, 0, 0);

        lock (Gate)
        {
            var generation = _generation;
            var token = ++_leaseSequence;
            var wasActive = Sources.Values.Sum() > 0;
            Sources.TryGetValue(source, out var count);
            Sources[source] = count + 1;
            ActiveLeases[token] = (source, generation);
            if (wasActive) return new Lease(source, generation, token);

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
            return new Lease(source, generation, token);
        }
    }

    /// <summary>
    /// 释放一个名称引用：先弹出该源最近一次 <see cref="Acquire(string)"/> 持有的租约（一条引用），
    /// 没有名称租约时才走旧的计数扣减（只减一次，不再一键移除同名源的全部引用）。
    /// </summary>
    internal static void Release(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return;

        Lease? popped = null;
        lock (Gate)
        {
            if (ManualLeases.TryGetValue(source, out var held) && held.Count > 0)
            {
                var index = held.Count - 1;
                popped = held[index];
                held.RemoveAt(index);
                if (held.Count == 0) ManualLeases.Remove(source);
            }
        }

        if (popped is not null)
        {
            // 走租约的唯一释放路径（含代次校验与空闲停表），不在此处再扣一次计数。
            popped.Dispose();
            return;
        }

        lock (Gate)
        {
            if (!Sources.TryGetValue(source, out var count) || count <= 0) return;
            if (count == 1) Sources.Remove(source);
            else Sources[source] = count - 1;
            // 旧式 Release 与 lease 混用时消费该源最早的身份，避免之后 lease.Dispose 再扣一次。
            var legacyToken = ActiveLeases
                .Where(pair => string.Equals(pair.Value.Source, source, StringComparison.Ordinal))
                .Select(pair => (long?)pair.Key)
                .FirstOrDefault();
            if (legacyToken is { } token) ActiveLeases.Remove(token);
        }

        ReleaseLastIfIdle(source);
    }

    private static void Release(string source, long generation, long token)
    {
        lock (Gate)
        {
            // Stop 已推进代次并清空租约；旧 lease 的迟到 Dispose 不得扣减新活动期。
            if (!ActiveLeases.TryGetValue(token, out var owner) ||
                owner.Generation != generation ||
                !string.Equals(owner.Source, source, StringComparison.Ordinal))
                return;
            ActiveLeases.Remove(token);
            if (!Sources.TryGetValue(source, out var count) || count <= 0) return;
            if (count == 1) Sources.Remove(source);
            else Sources[source] = count - 1;
        }

        ReleaseLastIfIdle(source);
    }

    private static void ReleaseLastIfIdle(string source)
    {
        string[] remaining;
        long ticks;
        long elapsed;
        string reason;

        lock (Gate)
        {
            if (Sources.Values.Sum() > 0) return;
            reason = "no-active-source";
            _lastReason = reason;
            StopTimerLocked();
            ticks = System.Threading.Interlocked.Read(ref _ticks);
            elapsed = Environment.TickCount64 - _lastStartMs;
            System.Threading.Interlocked.Increment(ref _stops);
            remaining = Sources.Where(pair => pair.Value > 0).Select(pair => pair.Key).ToArray();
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
            cleared = Sources.Values.Sum();
            if (cleared == 0 && _timer is null) return;
            Sources.Clear();
            ActiveLeases.Clear();
            // 名称租约随之作废：其 Dispose 会因代次不匹配而空转，但条目本身不得残留（否则下次同名 Acquire 会弹出旧租约）。
            ManualLeases.Clear();
            _generation++;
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
