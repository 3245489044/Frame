#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Modules.Foundations.Collections.Keyed;
using Modules.Frameworks.LayoutKernel.Abstractions;
using Modules.Regulation;

namespace Modules.Frameworks.LayoutKernel.Scheduling;

/// <summary>调度器配置（阈值默认值来自 <see cref="LayoutConvergencePolicy"/> 单一真源）。</summary>
public sealed class LayoutSchedulerOptions
{
    public int MaxReflowsPerScopePerFrame { get; init; } = LayoutConvergencePolicy.MaxReflowsPerScopePerFrame;
    public int DrainBudget { get; init; } = LayoutConvergencePolicy.DrainBudget;
    public int ReflowRetryBudget { get; init; } = LayoutConvergencePolicy.ReflowRetryBudget;
    public int MaxReflowRounds { get; init; } = LayoutConvergencePolicy.MaxReflowRounds;
    public int GeometrySweepIntervalMs { get; init; } = LayoutConvergencePolicy.GeometrySweepIntervalMs;

    /// <summary>调度表拍（毫秒）：由宿主注入，内核不读上层配置。</summary>
    public int RefreshTickMs { get; init; } = 16;
}

/// <summary>
/// 布局反应式调度器：以 scope 为键的 latest-wins 合并调度，UI 线程单消费者。
/// <para>同 scope 尺寸变化风暴合并为最终一次重算，期间新事件仅更新版本号（旧版本消费时判定过期而丢弃）。</para>
/// <para>帧边界：一次 drain = 一帧；同 scope 同帧最多执行 <see cref="LayoutSchedulerOptions.MaxReflowsPerScopePerFrame"/> 次，其余顺延。</para>
/// </summary>
public sealed class LayoutScheduler
{
    private readonly Func<IDispatcher?> _dispatcherResolver;
    private readonly Func<string, LayoutWorkResult> _work;
    private readonly LayoutSchedulerOptions _options;
    private readonly ILayoutClock _clock;
    private readonly ILayoutTrace? _trace;
    private readonly VersionedKeyedQueue<string, string> _pending;

    // work 失败按 scope 独立计费（与"滞留帧预算"分离，不能混用）：
    // 连续失败 ≤ DrainBudget → 重新入队重试；超限 → 终态隔离并通知收敛机，坏 scope 不空转也不永久停更。
    private readonly ConcurrentDictionary<string, int> _workFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _isolated = new(StringComparer.OrdinalIgnoreCase);
    private long _workFailureCount;

    // 预算耗尽重排判定（由宿主收敛状态机注入）：仅可重试状态可重排。
    private readonly Func<string, bool>? _shouldRetry;

    // 终态隔离回调（宿主注入）：预算耗尽超限时置 Abandoned 并退订触发源。
    private readonly Action<string>? _onBudgetExhausted;

    private long _frame;

    // 帧成本实测（用于推导滞留帧上限，不写常量）：帧间隔 EMA + 单次重排耗时历史峰值。
    private long _lastDrainStartTick;
    private double _frameIntervalMs;
    private double _maxWorkMs;

    /// <summary>本帧内被帧边界封顶挡下、顺延到下一帧的执行请求总数。</summary>
    private long _frameDeferrals;

    private readonly ConvergenceController _convergence;

    // 防重入守卫：work 内可能再 Schedule，同步路径下会重入 DrainAsync；
    // 顶层 drain 才允许跑预算隔离，嵌套调用直接返回，由外层循环吞新注册。
    private int _draining;
    private int _rerunRequested;

    public LayoutScheduler(
        Func<IDispatcher?> dispatcherResolver,
        Action<string> work,
        LayoutSchedulerOptions options,
        Func<string, bool>? shouldRetry = null,
        Action<string>? onBudgetExhausted = null,
        ILayoutClock? clock = null,
        ILayoutTrace? trace = null)
        : this(dispatcherResolver, WrapAction(work), options, shouldRetry, onBudgetExhausted, clock, trace)
    {
    }

    public LayoutScheduler(
        Func<IDispatcher?> dispatcherResolver,
        Func<string, bool> work,
        LayoutSchedulerOptions options,
        Func<string, bool>? shouldRetry = null,
        Action<string>? onBudgetExhausted = null,
        ILayoutClock? clock = null,
        ILayoutTrace? trace = null)
        : this(dispatcherResolver, WrapProgressFunc(work), options, shouldRetry, onBudgetExhausted, clock, trace)
    {
    }

    public LayoutScheduler(
        Func<IDispatcher?> dispatcherResolver,
        Func<string, LayoutWorkResult> work,
        LayoutSchedulerOptions options,
        Func<string, bool>? shouldRetry = null,
        Action<string>? onBudgetExhausted = null,
        ILayoutClock? clock = null,
        ILayoutTrace? trace = null)
    {
        _dispatcherResolver = dispatcherResolver ?? throw new ArgumentNullException(nameof(dispatcherResolver));
        _work = work ?? throw new ArgumentNullException(nameof(work));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        // 唤醒出口 = ScheduleDrain：执行期入队的唤醒由队列退出点必达补发，不再依赖每处调用点自己 Post。
        _pending = new VersionedKeyedQueue<string, string>(StringComparer.OrdinalIgnoreCase, ScheduleDrain);
        _shouldRetry = shouldRetry;
        _onBudgetExhausted = onBudgetExhausted;
        _clock = clock ?? SystemClock.Instance;
        _trace = trace;
        _convergence = new ConvergenceController(
            options.MaxReflowsPerScopePerFrame, 0, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>待重算作用域数（诊断用）。</summary>
    public int PendingScopeCount => _pending.Count;

    /// <summary>work 失败累计次数。</summary>
    public long WorkFailureCount => Interlocked.Read(ref _workFailureCount);

    /// <summary>被终态隔离的作用域数。</summary>
    public int IsolatedScopeCount => _isolated.Count;

    /// <summary>本帧被顺延的执行请求总数（可数判据：只增不减地记顺延，不记执行）。</summary>
    public long FrameDeferralCount => Interlocked.Read(ref _frameDeferrals);

    /// <summary>入队一次作用域重算（同 scope 旧版本自动失效，latest-wins）。</summary>
    public void Schedule(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
            return;

        // 新请求 = 外部给的一次"再试机会"：解除终态隔离并清零连续失败计数。
        if (_isolated.TryRemove(scope, out _))
        {
            _workFailures.TryRemove(scope, out _);
            Trace("LayoutScheduler_scope_revived", ("scope", scope));
        }

        _pending.Register(scope, scope);
        // 唤醒由队列的登记信号/退出点统一兑现（禁在此处另投一次，否则「执行期入队」又多一条旁路）。
    }

    /// <summary>
    /// 排空唤醒出口（队列登记时无 drain 在跑、或 drain 退出点仍有执行期入队时调用）。
    /// <para>dispatcher 缺失 ⇒ 同步排空；执行期重入 ⇒ 置 <see cref="_rerunRequested"/> 交给外层循环，避免递归加深栈。</para>
    /// </summary>
    private void ScheduleDrain()
    {
        var dispatcher = _dispatcherResolver();
        if (dispatcher == null)
        {
            // 调度器未注册（测试/装配期）→ 同步 Drain；drain 内再请求由外层循环消费，避免递归加深栈。
            if (Volatile.Read(ref _draining) != 0)
            {
                Interlocked.Exchange(ref _rerunRequested, 1);
                return;
            }

            _ = DrainAsync();
            return;
        }

        dispatcher.Post(() => _ = DrainAsync());
    }

    private async Task DrainAsync()
    {
        if (Interlocked.Exchange(ref _draining, 1) == 1)
            return;

        try
        {
            do
            {
                Interlocked.Exchange(ref _rerunRequested, 0);
                await DrainFrameAsync().ConfigureAwait(true);
            }
            while (Volatile.Read(ref _rerunRequested) != 0 && _pending.Count > 0);
        }
        finally
        {
            Interlocked.Exchange(ref _draining, 0);
        }
    }

    private async Task DrainFrameAsync()
    {
        var executed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var executedProgress = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var deferred = new List<string>();
        var workFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var frameStartTick = _clock.NowMs;
        if (_lastDrainStartTick != 0)
        {
            var interval = frameStartTick - _lastDrainStartTick;
            _frameIntervalMs = _frameIntervalMs <= 0 ? interval : _frameIntervalMs * 0.8 + interval * 0.2;
        }

        _lastDrainStartTick = frameStartTick;
        _convergence.PendingFrameBudget = LayoutConvergencePolicy.DerivePendingFrameBudget(
            _frameIntervalMs, _maxWorkMs, _options.RefreshTickMs);
        _convergence.BeginFrame(Interlocked.Increment(ref _frame));

        await _pending.DrainAllAsync(
            execute: (scope, entry, version) =>
            {
                // 帧边界：同帧已执行过 ⇒ 顺延到下一帧（重新登记），不 break、不计风暴、不误伤连锁重排。
                if (!_convergence.TryBeginExecution(scope))
                {
                    Interlocked.Increment(ref _frameDeferrals);
                    deferred.Add(scope);
                    Trace("LayoutScheduler_frame_deferred",
                        ("scope", scope),
                        ("frame", _convergence.Frame),
                        ("executionsThisFrame", _convergence.ExecutionsThisFrame(scope)));
                    return Task.FromResult(true);
                }

                executed.Add(scope);

                var workStarted = _clock.NowMs;
                var outcome = _work(scope);
                // 历史峰值缓慢衰减：帧成本不因偶发一次慢重排永久抬高滞留上限。
                _maxWorkMs = Math.Max(_maxWorkMs * 0.98, _clock.NowMs - workStarted);

                if (outcome.Succeeded)
                {
                    executedProgress[scope] = outcome.Progressed;
                    _workFailures.TryRemove(scope, out _);
                    return Task.FromResult(true);
                }

                Interlocked.Increment(ref _workFailureCount);
                var failures = _workFailures.AddOrUpdate(scope, 1, static (_, count) => count + 1);
                Trace("LayoutScheduler_work_failed",
                    ("scope", scope),
                    ("error", outcome.Failure!.Message),
                    ("exceptionType", outcome.Failure.GetType().Name),
                    ("attempt", failures));

                if (failures > _options.DrainBudget)
                {
                    // 终态隔离：可观测地摘除（不再无限重试），并通知收敛机退订触发源。
                    _isolated[scope] = 1;
                    _pending.TryRemove(scope);
                    _onBudgetExhausted?.Invoke(scope);
                    Trace("LayoutScheduler_scope_isolated",
                        ("scope", scope),
                        ("failures", failures),
                        ("error", outcome.Failure.Message));
                    return Task.FromResult(true);
                }

                workFailed.Add(scope);
                return Task.FromResult(true);
            },
            // 一帧只做一轮遍历：执行期新登记的键留到下一帧。
            maxPasses: 1);

        // 帧内顺延 / work 失败的 scope 重新登记：是否执行由下一帧的帧边界判定决定。
        foreach (var scope in deferred)
            _pending.Register(scope, scope);

        foreach (var scope in workFailed)
        {
            if (!_isolated.ContainsKey(scope))
                _pending.Register(scope, scope);
        }

        if (_pending.Count == 0)
        {
            // 本 drain 已清空（全部收敛）→ 复位滞留账，保证健康 scope 收敛后计数归零。
            _convergence.Reset();
            _workFailures.Clear();
            return;
        }

        Trace("LayoutScheduler_drain_budget_exhausted",
            ("budgetKind", "drain"),
            ("pendingCount", _pending.Count),
            ("frame", _convergence.Frame));

        // 帧尾分类（只用可数事实）：
        //   ① 本帧未执行 = 新请求 → 下一帧必消费（不参与 Drop/Abandon 判定）；
        //   ② 已执行且几何前进 → 连锁请求，下一帧继续；
        //   ③ 已执行但几何无变化 → 同输入自喂，立即摘除；
        //   ④ 已执行且失败/退避 → 交收敛机按滞留帧预算判 Retry/Drop/Abandon。
        var remaining = _pending.Snapshot();
        bool needsNextFrame = false;
        bool anyReschedulable = false;
        const string noteOnAbandon = "连续预算耗尽超上限，已终态隔离";
        const string noteOnDrop = "剩余 scope 无可重试（Blocked/Converged/Abandoned）";
        const string noteOnNoProgress = "已执行但几何无变化，同输入重复登记（自喂），摘除";
        foreach (var (key, _, _) in remaining)
        {
            if (_isolated.ContainsKey(key))
            {
                _pending.TryRemove(key);
                continue;
            }

            if (!executed.Contains(key))
            {
                needsNextFrame = true;
                continue;
            }

            if (executedProgress.TryGetValue(key, out bool progressed) && progressed
                && !workFailed.Contains(key))
            {
                needsNextFrame = true;
                continue;
            }

            // work 失败是显式的可重试事实，不因宿主收敛状态（Converged）被当成"无需重算"。
            bool retryable = workFailed.Contains(key) || (_shouldRetry?.Invoke(key) ?? true);
            var decision = _convergence.ClassifyRemaining(key, retryable);

            if (decision.Kind != ConvergenceDecisionKind.Retry)
            {
                _pending.TryRemove(key);
                if (decision.Kind == ConvergenceDecisionKind.Abandon)
                    _onBudgetExhausted?.Invoke(key);

                Trace("LayoutScheduler_drain_reschedule_giveup",
                    ("scope", key),
                    ("pendingCount", _pending.Count),
                    ("consecutive", decision.Attempt),
                    ("budgetKind", "drain"),
                    ("decision", decision.Kind.ToString()),
                    ("note", decision.Kind == ConvergenceDecisionKind.Abandon
                        ? noteOnAbandon
                        : executedProgress.ContainsKey(key) ? noteOnNoProgress : noteOnDrop));
                continue;
            }

            anyReschedulable = true;
        }

        // 帧尾结算：不在待重算集合里的键视为本轮收敛（滞留帧账清零，下一轮重新计）。
        var live = new List<string>(_pending.Count);
        foreach (var (key, _, _) in _pending.Snapshot())
            live.Add(key);
        _convergence.EndFrame(live);

        if ((needsNextFrame || anyReschedulable) && _pending.Count > 0)
            ScheduleDrain();
    }

    private static Func<string, LayoutWorkResult> WrapProgressFunc(Func<string, bool> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return scope =>
        {
            try
            {
                return work(scope) ? LayoutWorkResult.Completed : LayoutWorkResult.Satisfied;
            }
            catch (Exception ex)
            {
                return LayoutWorkResult.Failed(ex);
            }
        };
    }

    /// <summary>旧 <see cref="Action{T}"/> 形态适配：把逃逸异常在边界上转成失败值。</summary>
    private static Func<string, LayoutWorkResult> WrapAction(Action<string> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return scope =>
        {
            try
            {
                work(scope);
                return LayoutWorkResult.Completed;
            }
            catch (Exception ex)
            {
                return LayoutWorkResult.Failed(ex);
            }
        };
    }

    private void Trace(string key, params (string Key, object? Value)[] fields)
    {
        if (_trace == null)
            return;

        var map = new Dictionary<string, object?>(fields.Length);
        foreach (var (name, value) in fields)
            map[name] = value;
        _trace.Log(key, map);
    }

    private sealed class SystemClock : ILayoutClock
    {
        internal static readonly SystemClock Instance = new();
        public long NowMs => Environment.TickCount64;
    }
}
