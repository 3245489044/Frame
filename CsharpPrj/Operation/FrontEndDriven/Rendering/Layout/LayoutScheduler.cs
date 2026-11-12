#nullable enable

using System;
using System.Collections.Generic;
using FrontEndDriven.Diagnostics;
using TConfig.Abstractions;
using KernelAbstractions = Modules.Frameworks.LayoutKernel.Abstractions;
using KernelScheduling = Modules.Frameworks.LayoutKernel.Scheduling;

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
/// 布局反应式调度器（FED 适配层）：latest-wins 合并调度、帧边界顺延、失败计费、终态隔离、自喂摘除
/// 全部由 <see cref="KernelScheduling.LayoutScheduler"/>（Modules.Frameworks.LayoutKernel）承担，
/// 本类只做三处平台适配，不复制任何调度/收敛判定：
/// <list type="bullet">
///   <item><see cref="IUIDispatcher"/> → <see cref="KernelAbstractions.IDispatcher"/>（null 保持「同步消费」语义）；</item>
///   <item><see cref="FrontEndDrivenLog"/> → <see cref="KernelAbstractions.ILayoutTrace"/>；</item>
///   <item><c>Strategy...RefreshContract.TickMs</c> → <c>LayoutSchedulerOptions.RefreshTickMs</c>（刷新周期由宿主注入，内核不反向读上层配置）。</item>
/// </list>
/// 公开成员与构造重载保持原样，<see cref="LayoutSubsystem"/> 与既有单测无需改动。
/// </summary>
public sealed class LayoutScheduler
{
    // 刷新周期是本层唯一注入项（原实现由 LayoutConvergencePolicy 反向读 Strategy.Refresh，分层倒挂）。
    private static readonly KernelScheduling.LayoutSchedulerOptions Options = new()
    {
        RefreshTickMs = Strategy.Refresh.Model.RefreshContract.TickMs,
    };

    private readonly Func<IUIDispatcher?> _dispatcherResolver;
    private readonly KernelScheduling.LayoutScheduler _scheduler;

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
        ArgumentNullException.ThrowIfNull(work);

        _scheduler = new KernelScheduling.LayoutScheduler(
            ResolveDispatcher,
            AdaptWork(work),
            Options,
            shouldRetry,
            onBudgetExhausted,
            trace: TraceToLog.Instance);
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

    /// <summary>待重算作用域数（诊断用）。</summary>
    public int PendingScopeCount => _scheduler.PendingScopeCount;

    /// <summary>work 失败累计次数（诊断：大于 0 表示布局重算曾抛异常，已重试/隔离而非静默停更）。</summary>
    public long WorkFailureCount => _scheduler.WorkFailureCount;

    /// <summary>被终态隔离的作用域数（诊断/测试可读）。</summary>
    public int IsolatedScopeCount => _scheduler.IsolatedScopeCount;

    /// <summary>本帧内被帧边界封顶挡下、顺延到下一帧的执行请求总数（判据：它只增不减地记顺延，不记执行）。</summary>
    internal long FrameDeferralCount => _scheduler.FrameDeferralCount;

    /// <summary>入队一次作用域重算（同 scope 旧版本自动失效，latest-wins）。</summary>
    public void Schedule(string scope) => _scheduler.Schedule(scope);

    private KernelAbstractions.IDispatcher? ResolveDispatcher()
    {
        var dispatcher = _dispatcherResolver();
        // null = 调度器未注册（测试/装配期）：内核据此走同步消费，保持原同步语义。
        return dispatcher == null ? null : new UiDispatcherPort(dispatcher);
    }

    /// <summary>FED 结果值 → 内核结果值（只搬运失败原因与「是否前进」，不新增判定）。</summary>
    private static Func<string, KernelAbstractions.LayoutWorkResult> AdaptWork(Func<string, LayoutWorkResult> work)
        => scope =>
        {
            var result = work(scope);
            if (result.Failure is { } failure)
                return KernelAbstractions.LayoutWorkResult.Failed(failure);

            return result.Progressed
                ? KernelAbstractions.LayoutWorkResult.Completed
                : KernelAbstractions.LayoutWorkResult.Satisfied;
        };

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

    /// <summary>UI 交付口适配：内核只认识「投递一个 Action」。</summary>
    private sealed class UiDispatcherPort : KernelAbstractions.IDispatcher
    {
        private readonly IUIDispatcher _dispatcher;

        internal UiDispatcherPort(IUIDispatcher dispatcher) => _dispatcher = dispatcher;

        public void Post(Action action) => _dispatcher.Post(action);
    }

    /// <summary>结构化追踪适配：内核给「键 + 字段字典」，本层落 FED 日志门面（模板字段名保持不变）。</summary>
    private sealed class TraceToLog : KernelAbstractions.ILayoutTrace
    {
        internal static readonly TraceToLog Instance = new();

        public void Log(string key, IReadOnlyDictionary<string, object?> fields)
            => FrontEndDrivenLog.Log(key, fields);
    }
}
