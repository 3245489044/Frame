#nullable enable

using System;
using System.Threading;

namespace Share.RefreshBeat;

/// <summary>
/// 间隔节拍泵（载体无关）：固定间隔起拍 + 单飞 + 拍序账 + 预算终止 + 平台投递注入。
/// <para>计量经 <see cref="TimeProvider"/>（本类不持有任何 Timer/窗口/控件类型）；投递经 <c>post</c> 注入，
/// 平台侧返回「是否投递成功」（WinForms 实现 = <c>Control.BeginInvoke</c>）。</para>
/// <para>单飞唯一实现 = <see cref="BeatGate"/>：已在飞/已在投递的请求只记 <see cref="BeatGate.NoteSkipped"/>，
/// 不排队第二条拍（防 UI 消息队列堆积；`BeginInvoke` 不像 WM_TIMER 会自动合并）。</para>
/// <para>与 <c>WinFormsFrameTickSource</c> 的差异（禁互相替换）：后者可见性变化即停/起表、空闲补位；
/// 本泵按固定间隔持续起拍（隐藏宿主仍推进），因此适合「宿主可能不可见」的起表场景。</para>
/// </summary>
public sealed class IntervalTickPump : IDisposable
{
    private readonly int _intervalMs;
    private readonly int _tickBudget;
    private readonly Func<bool> _canAdvance;
    private readonly Action<int> _onTick;
    private readonly Action<string>? _onStop;
    private readonly TimeProvider _clock;
    private readonly Func<Action, bool> _post;
    private readonly BeatGate _gate = new();

    private ITimer? _timer;
    private int _ticks;
    private int _stopped;

    /// <param name="intervalMs">固定间隔（毫秒；必须 &gt; 0）。</param>
    /// <param name="tickBudget">拍预算（必须 &gt; 0；耗尽 ⇒ 停止并回调 <paramref name="onStop"/>("budget")）。</param>
    /// <param name="canAdvance">推进门（无副作用；false ⇒ 本拍放弃，不停止）。</param>
    /// <param name="onTick">拍体（参数 = 本拍序号，从 1 起）。</param>
    /// <param name="onStop">停止回调（参数 = 原因码；由调用方给词，本类不造词表）。</param>
    /// <param name="clock">计时源（测试注入假钟）。</param>
    /// <param name="post">平台投递（返回 false = 宿主不可投递 ⇒ 停止，原因 "delivery-failed"）。</param>
    public IntervalTickPump(
        int intervalMs,
        int tickBudget,
        Func<bool> canAdvance,
        Action<int> onTick,
        Action<string>? onStop,
        TimeProvider clock,
        Func<Action, bool> post)
    {
        if (intervalMs <= 0) throw new ArgumentOutOfRangeException(nameof(intervalMs), intervalMs, "间隔必须为正。");
        if (tickBudget <= 0) throw new ArgumentOutOfRangeException(nameof(tickBudget), tickBudget, "拍预算必须为正。");
        _intervalMs = intervalMs;
        _tickBudget = tickBudget;
        _canAdvance = canAdvance ?? throw new ArgumentNullException(nameof(canAdvance));
        _onTick = onTick ?? throw new ArgumentNullException(nameof(onTick));
        _onStop = onStop;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _post = post ?? throw new ArgumentNullException(nameof(post));
    }

    /// <summary>累计已计入的拍数（含因推进门拒绝而放弃者；与历史 ticker 口径一致）。</summary>
    public int Ticks => Volatile.Read(ref _ticks);

    /// <summary>是否已起拍且未停止。</summary>
    public bool Running => Volatile.Read(ref _stopped) == 0 && Volatile.Read(ref _timer) is not null;

    /// <summary>起表（幂等；已停止后不再起表）。</summary>
    public void Start()
    {
        if (Volatile.Read(ref _stopped) != 0) return;
        if (Volatile.Read(ref _timer) is not null) return;

        var interval = TimeSpan.FromMilliseconds(_intervalMs);
        var timer = _clock.CreateTimer(static state => ((IntervalTickPump)state!).OnTimer(), this, interval, interval);
        if (Interlocked.CompareExchange(ref _timer, timer, null) is not null) timer.Dispose();
    }

    /// <summary>停表（幂等）；<paramref name="reason"/> 非空时恰回调一次 <c>onStop</c>。</summary>
    public void Stop(string? reason = null)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;

        var timer = Interlocked.Exchange(ref _timer, null);
        if (timer is not null)
        {
            try { timer.Dispose(); } catch (ObjectDisposedException) { }
        }

        _gate.AbandonFlight();
        if (reason is null) return;
        try { _onStop?.Invoke(reason); } catch { /* 停止回调不得反噬停止路径 */ }
    }

    /// <summary>释放（不回调 onStop）。</summary>
    public void Dispose() => Stop();

    private void OnTimer()
    {
        if (Volatile.Read(ref _stopped) != 0) return;
        if (!_gate.Request())
        {
            _gate.NoteSkipped();
            return;
        }

        PostDrain();
    }

    private void PostDrain()
    {
        bool posted;
        try { posted = _post(Drain); }
        catch { posted = false; }

        if (posted) return;
        _gate.AbandonFlight();
        Stop("delivery-failed");
    }

    private void Drain()
    {
        if (Volatile.Read(ref _stopped) != 0)
        {
            _gate.AbandonFlight();
            return;
        }

        var target = _gate.Target;
        try
        {
            var tick = Interlocked.Increment(ref _ticks);
            if (tick > _tickBudget)
            {
                _gate.AbandonFlight();
                Stop("budget");
                return;
            }

            if (!_canAdvance())
            {
                _gate.AbandonFlight();
                return;
            }

            _onTick(tick);
        }
        catch (Exception)
        {
            _gate.AbandonFlight();
            Stop("failed");
            return;
        }

        _gate.MarkServed(target);
        if (Volatile.Read(ref _stopped) != 0)
        {
            _gate.AbandonFlight();
            return;
        }

        // 执行期间到达的请求由在飞权移交追补；不引入第二条投递车道。
        if (_gate.Release()) PostDrain();
    }
}
