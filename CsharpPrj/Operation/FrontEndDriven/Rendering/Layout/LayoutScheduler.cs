#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FrontEndDriven.Diagnostics;
using FrameworkAbstractions.Framework;
using Modules.Regulation;
using TConfig.Abstractions;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 单次布局 work 的结果：失败是**返回值**而不是逃逸异常——<see cref="Failure"/> 为 null 表示成功
/// （<c>default</c> 同样表示成功，但不算「前进」；需要表达"执行了但几何没变"请返回 <see cref="Satisfied"/>）。
/// 不存在「失败但没有原因」的表示，从类型上杜绝把异常吞成「无事发生」。
/// </summary>
public readonly struct LayoutWorkResult
{
    private LayoutWorkResult(Exception? cause, bool progressed)
    {
        Failure = cause;
        Progressed = progressed;
    }

    public Exception? Failure { get; }

    /// <summary>
    /// 本次执行是否让几何/基准前进了一步（可数事实，由 work 自己给出）。
    /// 调度器只用它区分「执行后仍被重新登记」是连锁前进还是自喂重复——不用等待、不用次数阈值。
    /// </summary>
    public bool Progressed { get; }

    public bool Succeeded => Failure is null;

    /// <summary>成功且前进了一步（旧 <see cref="Action{T}"/> 形态无法细分，一律按前进处理）。</summary>
    public static LayoutWorkResult Completed => new(null, true);

    /// <summary>成功但几何没有任何变化（同输入重复执行 = 自喂）。</summary>
    public static LayoutWorkResult Satisfied => new(null, false);

    public static LayoutWorkResult Failed(Exception cause) =>
        new(cause ?? throw new ArgumentNullException(nameof(cause)), false);
}

/// <summary>
/// 布局反应式调度器（LayoutScheduler）：以 scope 为键的 latest-wins 合并调度，UI 线程单消费者。
/// 收敛 RenderRequestQueue 的 scope+version 去重模式：同 scope 尺寸变化风暴合并为最终一次重算，
/// 期间新事件仅更新版本号（旧版本消费时经 TryConsumeIfLatest 判定过期而丢弃）。
/// </summary>
public sealed class LayoutScheduler
{
    private readonly Func<IUIDispatcher?> _dispatcherResolver;
    private readonly Func<string, LayoutWorkResult> _work;
    private readonly VersionedKeyedQueue<string, string> _pending = new(StringComparer.OrdinalIgnoreCase);

    // work 失败按 scope 独立计费（ConvergenceController 只统计「排空预算」这一维度，不能混用）：
    //   连续失败 ≤ DrainBudget → 记录 + 重新入队重试；超限 → 终态隔离（移出待办 + 上报收敛机 + 日志），
    // 因此坏 scope 不会「抛一次异常就永久停更」，也不会无限空转。
    private readonly ConcurrentDictionary<string, int> _workFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _isolated = new(StringComparer.OrdinalIgnoreCase);
    private long _workFailureCount;

    // 预算耗尽重排判定（由 LayoutSubsystem 收敛状态机注入）：仅 Retrying 可重试，Blocked/Converged/Abandoned 不重排。
    // null（测试态独立构造）→ 一律视为可重试（默认 true），保留「不静默滞留」护栏。
    private readonly Func<string, bool>? _shouldRetry;

    // 终态隔离回调（LayoutSubsystem 注入）：scope 预算耗尽超限时通知收敛机置 Abandoned 并退订宿主几何，
    // 从触发源上掐断「无法物理收敛 scope」跨 drain 反复重新入队的空转。
    private readonly Action<string>? _onBudgetExhausted;

    // 收敛阈值单源：MaxReflowsPerScopePerFrame / DrainBudget 定义见
    // LayoutConvergencePolicy（确定性收敛状态机的阈值单一权威），滞留帧上限由实测帧成本推导，本处不再散落硬编码。

    // 帧边界（E-09）：一次 drain = 一帧（一次 UI 调度轮次）。
    // 判定维度 = 帧：同帧同 scope 最多执行 MaxReflowsPerScopePerFrame 次，其余顺延到下一帧；
    // 不再有「同拍连续 16 次」阈值、也不再用 maxPasses 在一次 drain 里反复消化（那等于同帧多拍）。
    private long _frame;

    // 帧成本实测（用于推导滞留帧上限，不写常量）：
    //   帧间隔 = 相邻两次 drain 起点之差（EMA）；单次重排耗时 = `_work` 实际耗时（缓慢衰减的历史峰值）。
    private long _lastDrainStartTick;
    private double _frameIntervalMs;
    private double _maxWorkMs;

    // E-09 可数判据：本帧内被顺延（同 scope 第二次执行请求）的次数。恒 ≥0，且不产生实际重排。
    private long _frameDeferrals;

    /// <summary>本帧内被帧边界封顶挡下、顺延到下一帧的执行请求总数（判据：它只增不减地记顺延，不记执行）。</summary>
    internal long FrameDeferralCount => Interlocked.Read(ref _frameDeferrals);

    // 收敛控制律（Modules.Regulation 单一实现）：帧内执行账 + 跨帧滞留账。
    // 阈值来自 LayoutConvergencePolicy（帧口径），控制律本身不再散落；滞留上限每帧由实测帧成本推导后注入。
    private readonly ConvergenceController _convergence = new(
        LayoutConvergencePolicy.MaxReflowsPerScopePerFrame,
        0,
        StringComparer.OrdinalIgnoreCase);

    // 防重入守卫（独立于 VersionedKeyedQueue 内部 _draining）：`_work` 内可能再 Schedule（如 Reflow→RequestReflow），
    // 同步路径下会重入 DrainAsync。若嵌套 DrainAsync 在 DrainAllAsync 的重入守卫下"不消费"却仍执行预算/隔离逻辑，
    // 会误隔离健康 scope（压力测实测）——故顶层 drain 才允许跑预算隔离，嵌套调用直接返回，由外层 while 吞新注册。
    private int _draining;

    // 同步路径（无 dispatcher）的"下一帧"请求：由 DrainAsync 的外层循环消费，不递归调用。
    private int _rerunRequested;

    public LayoutScheduler(
        Func<IUIDispatcher?> dispatcherResolver,
        Action<string> work,
        Func<string, bool>? shouldRetry = null,
        Action<string>? onBudgetExhausted = null)
        : this(dispatcherResolver, WrapAction(work), shouldRetry, onBudgetExhausted)
    {
    }

    public LayoutScheduler(
        Func<IUIDispatcher?> dispatcherResolver,
        Func<string, LayoutWorkResult> work,
        Func<string, bool>? shouldRetry = null,
        Action<string>? onBudgetExhausted = null)
    {
        _dispatcherResolver = dispatcherResolver ?? throw new ArgumentNullException(nameof(dispatcherResolver));
        _work = work ?? throw new ArgumentNullException(nameof(work));
        _shouldRetry = shouldRetry;
        _onBudgetExhausted = onBudgetExhausted;
    }

    /// <summary>
    /// 「是否前进」形态：work 返回 true 表示本次执行改变了基准/几何。异常仍由边界转成失败值，
    /// 使调度器能区分「连锁前进」与「同输入自喂」——判据来自执行结果，不来自等待或次数。
    /// </summary>
    public LayoutScheduler(
        Func<IUIDispatcher?> dispatcherResolver,
        Func<string, bool> work,
        Func<string, bool>? shouldRetry = null,
        Action<string>? onBudgetExhausted = null)
        : this(dispatcherResolver, WrapProgressFunc(work), shouldRetry, onBudgetExhausted)
    {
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

    /// <summary>旧 <see cref="Action{T}"/> 形态适配：把逃逸异常在边界上转成 <see cref="LayoutWorkResult"/>，
    /// 使调度器的失败处理始终是「读返回值」这一条路径（不再依赖就地 try/catch 吞掉）。</summary>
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

    /// <summary>待重算作用域数（诊断用）。</summary>
    public int PendingScopeCount => _pending.Count;

    /// <summary>work 失败累计次数（诊断：大于 0 表示布局重算曾抛异常，已重试/隔离而非静默停更）。</summary>
    public long WorkFailureCount => Interlocked.Read(ref _workFailureCount);

    /// <summary>被终态隔离的作用域数（诊断/测试可读）。</summary>
    public int IsolatedScopeCount => _isolated.Count;

    /// <summary>入队一次作用域重算（同 scope 旧版本自动失效，latest-wins）。</summary>
    public void Schedule(string scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
            return;

        // 新的调度请求 = 外部触发的一次「再给它机会」：解除终态隔离并清零连续失败计数。
        if (_isolated.TryRemove(scope, out _))
        {
            _workFailures.TryRemove(scope, out _);
            FrontEndDrivenLog.Log("LayoutScheduler_scope_revived", new { scope });
        }

        _pending.Register(scope, scope);
        ScheduleDrain();
    }

    private void ScheduleDrain()
    {
        var dispatcher = _dispatcherResolver();
        if (dispatcher == null)
        {
            // 调度器未注册（测试/装配期）→ 同步 Drain（单消费者在调用线程直接执行，保持同步语义）。
            // 若当前正处在 drain 内（工作项再次请求），由外层 drain 循环消费，避免递归加深调用栈。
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

    /// <summary>
    /// 单消费者：一帧一轮 drain；同步路径（无 dispatcher）由外层循环消费"下一帧"请求。
    /// 帧边界判定（同 scope 一帧至多执行一次）之外，本方法只区分两种「排空后仍在队列里」的键：
    /// <list type="bullet">
    ///   <item>本帧未取得执行位的新请求（顺延 / 执行期新注册）→ 保证下一帧消费，不做任何滞留计费；</item>
    ///   <item>本帧执行过但仍被重新注册 → 按 work 返回的 <see cref="LayoutWorkResult.Progressed"/> 分流：
    ///     前进 = 连锁下一步（下一帧继续）；无变化 = 同输入自喂（立即摘除）；
    ///     失败/退避中 = 交给收敛机按滞留帧预算判定 Retry/Drop/Abandon。</item>
    /// </list>
    /// 两者不可混判：新请求没有「未收敛」事实，若交给 <c>ShouldRetry</c> 判定，
    /// Converged scope 的新请求会被 Drop（旧实现），真实几何变化要等下一次 1Hz 兜底扫描才生效。
    /// </summary>
    private async Task DrainAsync()
    {
        // 防重入：drain 进行中再触发 ScheduleDrain → 置 _rerunRequested，由本方法的外层循环消费（同步路径）。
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
        // 本帧真正进入 work 的 scope：用于把「新请求」与「执行后仍滞留」分开（帧尾唯一判据）。
        var executed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var executedProgress = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // 该次执行是否让几何前进
        var deferred = new List<string>();
        var workFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 帧边界：本帧已执行账清空；跨帧滞留账保留（排空即复位）。
        var frameStartTick = Environment.TickCount64;
        if (_lastDrainStartTick != 0)
        {
            var interval = frameStartTick - _lastDrainStartTick;
            _frameIntervalMs = _frameIntervalMs <= 0 ? interval : _frameIntervalMs * 0.8 + interval * 0.2;
        }

        _lastDrainStartTick = frameStartTick;
        // 滞留帧上限按「一个表拍能容纳多少帧」推导（帧成本取实测帧间隔与实测重排耗时的较大者），不写死常量。
        _convergence.PendingFrameBudget =
            LayoutConvergencePolicy.DerivePendingFrameBudget(_frameIntervalMs, _maxWorkMs);
        _convergence.BeginFrame(Interlocked.Increment(ref _frame));

        await _pending.DrainAllAsync(
            execute: (scope, entry, version) =>
            {
                // 帧边界判定（替代原「同拍同一 scope 连续 16 次即中断」）：
                // 同帧已执行过 ⇒ 顺延到下一帧（重新登记），不 break、不计风暴、不误伤合法连锁重排。
                if (!_convergence.TryBeginExecution(scope))
                {
                    // E-09 可数判据：同帧同 scope 的第二次执行请求只会落在这里（顺延），不会真的执行。
                    Interlocked.Increment(ref _frameDeferrals);
                    deferred.Add(scope);
                    FrontEndDrivenLog.Log("LayoutScheduler_frame_deferred",
                        new { scope, frame = _convergence.Frame, executionsThisFrame = _convergence.ExecutionsThisFrame(scope) });
                    return Task.FromResult(true);
                }

                executed.Add(scope);

                // work 的结果是值：成功/失败都走同一判定，不存在「异常被就地 try/catch 吃掉」的分支。
                var workStarted = Environment.TickCount64;
                var outcome = _work(scope);
                // 历史峰值缓慢衰减：帧成本不会因偶发一次慢重排永久抬高滞留上限。
                _maxWorkMs = Math.Max(_maxWorkMs * 0.98, Environment.TickCount64 - workStarted);
                if (outcome.Succeeded)
                {
                    executedProgress[scope] = outcome.Progressed;
                    _workFailures.TryRemove(scope, out _);
                    return Task.FromResult(true);
                }

                Interlocked.Increment(ref _workFailureCount);
                var failures = _workFailures.AddOrUpdate(scope, 1, static (_, count) => count + 1);
                FrontEndDrivenLog.Log("LayoutScheduler_work_failed", new
                {
                    scope,
                    error = outcome.Failure!.Message,
                    exceptionType = outcome.Failure.GetType().Name,
                    stack = outcome.Failure.StackTrace,
                    attempt = failures,
                });

                if (failures > LayoutConvergencePolicy.DrainBudget)
                {
                    // 终态隔离：可观测地摘除（不再无限重试），并通知收敛机退订触发源，避免后续重新入队空转。
                    _isolated[scope] = 1;
                    _pending.TryRemove(scope);
                    _onBudgetExhausted?.Invoke(scope);
                    FrontEndDrivenLog.Log("LayoutScheduler_scope_isolated", new
                    {
                        scope,
                        failures,
                        error = outcome.Failure.Message,
                    });
                    return Task.FromResult(true);
                }

                workFailed.Add(scope);
                return Task.FromResult(true);
            },
            // 一帧只做一轮遍历：执行期新登记的键留到下一帧（帧边界），不在同一次 drain 里反复消化。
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
            // 本 drain 已清空（scope 全部收敛）→ 复位全部滞留账，保证健康 scope 收敛后计数归零、不积累误判。
            _convergence.Reset();
            _workFailures.Clear();
            return;
        }

        FrontEndDrivenLog.Log("LayoutScheduler_drain_budget_exhausted",
            new { budgetKind = "drain", pendingCount = _pending.Count, frame = _convergence.Frame });

        // 帧尾分类（per-scope，只用可数事实，不用等待/次数阈值）：
        //   ① 本帧未执行 = 新请求 → 下一帧必消费（它没有「未收敛」事实，不得参与 Drop/Abandon 判定）；
        //   ② 本帧执行过且几何前进了一步（work 返回 Progressed）→ 连锁请求，下一帧继续；
        //   ③ 本帧执行过但几何无变化（同输入重复排自己 = 自喂）→ 立即摘除，不重复重排；
        //   ④ 已执行、失败或在退避中 → 交给收敛机按滞留帧预算判 Retry/Drop/Abandon。
        var remaining = _pending.Snapshot();
        bool needsNextFrame = false;
        bool anyReschedulable = false;
        const string noteOnAbandon = "连续预算耗尽超上限，已终态隔离";
        const string noteOnDrop = "剩余 scope 无可重试（Blocked/Converged/Abandoned）";
        const string noteOnNoProgress = "已执行但几何无变化，同输入重复登记（自喂），摘除";
        foreach (var (key, _, _) in remaining)
        {
            // 已由 work 失败预算终态隔离：摘除即可，不再重复通知收敛机（避免同一 scope 二次 Abandon）。
            if (_isolated.ContainsKey(key))
            {
                _pending.TryRemove(key);
                continue;
            }

            if (!executed.Contains(key))
            {
                needsNextFrame = true; // 新请求：下一帧必须消费
                continue;
            }

            if (executedProgress.TryGetValue(key, out bool progressed) && progressed
                && !workFailed.Contains(key))
            {
                needsNextFrame = true; // 执行后几何前进但仍被重新登记 ⇒ 连锁下一步
                continue;
            }

            // work 失败是显式的可重试事实，不因收敛状态（Converged）被当成"无需重算"。
            bool retryable = workFailed.Contains(key) || (_shouldRetry?.Invoke(key) ?? true);
            var decision = _convergence.ClassifyRemaining(key, retryable);

            if (decision.Kind != ConvergenceDecisionKind.Retry)
            {
                // 终态：从待重算移除（scope 不应长期滞留）；超限且可重试 → 通知收敛机隔离。
                _pending.TryRemove(key);
                if (decision.Kind == ConvergenceDecisionKind.Abandon)
                    _onBudgetExhausted?.Invoke(key);
                FrontEndDrivenLog.Log("LayoutScheduler_drain_reschedule_giveup",
                    new
                    {
                        scope = key,
                        pendingCount = _pending.Count,
                        consecutive = decision.Attempt,
                        budgetKind = "drain",
                        decision = decision.Kind.ToString(),
                        note = decision.Kind == ConvergenceDecisionKind.Abandon
                            ? noteOnAbandon
                            : executedProgress.ContainsKey(key) ? noteOnNoProgress : noteOnDrop
                    });
                continue;
            }

            anyReschedulable = true; // 仍在退避预算内的可重试 scope → 消化剩余
        }

        // 帧尾结算：已不在待重算集合里的键视为本轮收敛（滞留帧账清零，下一轮重新计），
        // 这是「帧口径」的复位点——不靠「连续预算耗尽 3 次」这种无时间窗次数。
        var live = new List<string>(_pending.Count);
        foreach (var (key, _, _) in _pending.Snapshot()) live.Add(key);
        _convergence.EndFrame(live);

        if ((needsNextFrame || anyReschedulable) && _pending.Count > 0)
            ScheduleDrain();
    }
}
