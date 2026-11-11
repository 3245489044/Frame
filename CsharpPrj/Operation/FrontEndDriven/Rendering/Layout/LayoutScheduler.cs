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
/// 单次布局 work 的结果：失败是**返回值**而不是逃逸异常——<c>default</c> 表示成功（无失败原因），
/// 不存在「失败但没有原因」的表示，从类型上杜绝把异常吞成「无事发生」。
/// </summary>
public readonly struct LayoutWorkResult
{
    private LayoutWorkResult(Exception cause) => Failure = cause;

    public Exception? Failure { get; }

    public bool Succeeded => Failure is null;

    public static LayoutWorkResult Completed => default;

    public static LayoutWorkResult Failed(Exception cause) =>
        new(cause ?? throw new ArgumentNullException(nameof(cause)));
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

    // 收敛阈值单源：MaxDrainPasses / ReflowStormThreshold / DrainBudget 定义见
    // LayoutConvergencePolicy（确定性收敛状态机的阈值单一权威），本处不再散落硬编码。

    // 收敛控制律（Modules.Regulation 单一实现）：风暴跟踪 + 按键预算耗尽重试/终态隔离。
    // 阈值来自 LayoutConvergencePolicy（UI 体验调参仍留在本工程），控制律本身不再散落。
    private readonly ConvergenceController _convergence = new(
        LayoutConvergencePolicy.ReflowStormThreshold,
        LayoutConvergencePolicy.DrainBudget,
        StringComparer.OrdinalIgnoreCase);

    // 防重入守卫（独立于 VersionedKeyedQueue 内部 _draining）：`_work` 内可能再 Schedule（如 Reflow→RequestReflow），
    // 同步路径下会重入 DrainAsync。若嵌套 DrainAsync 在 DrainAllAsync 的重入守卫下"不消费"却仍执行预算/隔离逻辑，
    // 会误隔离健康 scope（压力测实测）——故顶层 drain 才允许跑预算隔离，嵌套调用直接返回，由外层 while 吞新注册。
    private int _draining;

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
            _ = DrainAsync();
            return;
        }

        dispatcher.Post(() => _ = DrainAsync());
    }

    /// <summary>
    /// 单消费者：对每个有待重算作用域仅执行最新版本（过期丢弃），执行后出队。
    /// drain 循环骨架（重入守卫 / 快照 / 版本去重 / 预算 / try/finally / while 吞执行期新请求）收敛到
    /// <see cref="VersionedKeyedQueue{TKey,TEntry}.DrainAllAsync"/>；本方法仅提供最新版本执行的 work 委托，
    /// 并在其中做「重排风暴护栏」（同一 scope 连续重排超阈值 → 记告警并返回 false = break，与原实现逐行一致的终止语义）。
    /// 预算用尽仍有剩余 → 按 scope 独立计费，仍在排空预算内（<see cref="LayoutConvergencePolicy.DrainBudget"/>）的可重试
    /// scope 有限次重新调度消化剩余；超限或无可重试的 scope 终态隔离（移出待重算 + 通知收敛机 Abandoned）。
    /// </summary>
    private async Task DrainAsync()
    {
        // 防重入：drain 进行中再触发 ScheduleDrain → 嵌套 DrainAsync 直接返回。
        // 由外层 drain 的 DrainAllAsync `while(_latest.Count>0)` 循环吞掉执行期新注册，确保不重复消费；
        // 同时杜绝「嵌套 drain 在重入守卫下未消费却仍执行预算/隔离」误伤健康 scope。
        if (Interlocked.Exchange(ref _draining, 1) == 1)
            return;

        // F4.5：风暴 scope 已被 TryConsumeIfLatest 出队；不能再「只 break 不登记」直接丢弃。
        // 记入本 pass 集合，drain 返回后重新登记，交给尾部预算逻辑决定 重试/终态隔离（不静默丢任务）。
        var stormed = new List<string>();

        // work 抛异常的作用域不能就此出队（旧实现 catch 后直接出队 ⇒ 该 scope 布局永久停更）。
        // 记入本 pass 集合，drain 返回后重新登记，交给下方预算逻辑决定 重试/终态隔离。
        var workFailed = new List<string>();

        try
        {
            _convergence.BeginPass();

            await _pending.DrainAllAsync(
                execute: (scope, entry, version) =>
                {
                    // 重排风暴护栏：单次 Drain 内同一 scope 连续重排超过阈值 → 记告警并终止本 pass 剩余遍历，
                    // 避免 `_work` 内对同一 scope 反复 Schedule 造成 ScheduleDrain 重入无限风暴。
                    // （正常路径下一 scope 的 reflow 不会无界重排自身；此处仅护栏，不吞正确任务——
                    //  风暴 scope 已被 DrainAllAsync 经 TryConsumeIfLatest 出队且未执行 _work，
                    //  本 pass 结束后会重新登记，由预算逻辑重试或终态隔离。）
                    if (!_convergence.TrackExecution(scope))
                    {
                        stormed.Add(scope);
                        FrontEndDrivenLog.Log("LayoutScheduler_reflow_storm",
                            new { scope, consecutive = _convergence.ConsecutiveCount });
                        return Task.FromResult(false); // = 原 `break`：终止本 pass 剩余遍历
                    }

                    // work 的结果是值：成功/失败都走同一判定，不存在「异常被就地 try/catch 吃掉」的分支。
                    var outcome = _work(scope);
                    if (outcome.Succeeded)
                    {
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
                maxPasses: QueueDrainPolicy.MaxPassesPerDrain);
        }
        finally
        {
            // 消费阶段结束即释放守卫，使预算逻辑尾部的 ScheduleDrain（同步路径）可正常再入。
            Interlocked.Exchange(ref _draining, 0);
        }

        // F4.5：被风暴中断的 scope 重新入队（未被 _work 执行过，不存在重复执行），
        // 由下方预算判定收敛：仍在预算内 → 重试；超出 → Abandoned 并通知收敛机隔离。
        foreach (var scope in stormed)
        {
            if (_pending.Count < QueueDrainPolicy.MaxPassesPerDrain * 8)
                _pending.Register(scope, scope);
        }

        // work 失败（未达隔离阈值）的 scope 重新入队：下一次 drain 重试，绝不让它永久消失。
        foreach (var scope in workFailed)
        {
            if (!_isolated.ContainsKey(scope) &&
                _pending.Count < QueueDrainPolicy.MaxPassesPerDrain * 8)
                _pending.Register(scope, scope);
        }

        if (_pending.Count == 0)
        {
            // 本 drain 已清空（scope 全部收敛）→ 复位全部预算耗尽计数（per-scope），
            // 保证健康 scope 收敛后计数归零、不积累误判。
            _convergence.Reset();
            _workFailures.Clear();
            return;
        }

        FrontEndDrivenLog.Log("LayoutScheduler_drain_budget_exhausted",
            new { budgetKind = "drain", pendingCount = _pending.Count });

        // 四态化隔离（per-scope）：预算耗尽计费按 scope 计——单条坏 scope 不再毒化全局重排。
        // 对每个「执行 _work 后仍被重新入队、未物理收敛」的 scope：
        //   ① 递增其独立预算耗尽计数；
        //   ② 超过 DrainBudget → 终态隔离：通知收敛机（_onBudgetExhausted → Abandon(drain) + 退订宿主几何，
        //      掐断后续重新入队），并移出待重算，不再重排（杜绝不可收敛 scope 无限自激）；
        //   ③ 未超限但状态为 Blocked/Converged/Abandoned（无可重试）→ 移出待重算，不静默滞留。
        // 预算计数仅队列整体清空时复位（见下方 final），健康 scope 收敛即复位，不积累误判。
        var remaining = _pending.Snapshot();
        bool anyReschedulable = false;
        const string noteOnAbandon = "连续预算耗尽超上限，已终态隔离";
        const string noteOnDrop = "剩余 scope 无可重试（Blocked/Converged/Abandoned）";
        foreach (var (key, _, _) in remaining)
        {
            // 已由 work 失败预算终态隔离：摘除即可，不再重复通知收敛机（避免同一 scope 二次 Abandon）。
            if (_isolated.ContainsKey(key))
            {
                _pending.TryRemove(key);
                continue;
            }

            bool retryable = _shouldRetry?.Invoke(key) ?? true;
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
                        note = decision.Kind == ConvergenceDecisionKind.Abandon
                            ? noteOnAbandon
                            : noteOnDrop
                    });
                continue;
            }

            anyReschedulable = true; // 仍在退避预算内的可重试 scope → 消化剩余
        }

        if (anyReschedulable && _pending.Count > 0)
            ScheduleDrain();
    }
}
