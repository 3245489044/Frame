
#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ECS.Bridge;
using ECS.Core;
using FrameworkAbstractions.WinFormsAbstractions;
using FrontEndDriven.ControlLookup;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.ControlInteraction.Output;
using ParameterResolver.Utilities;
using Modules.Threading;
using Modules.EventFramework.Bus;
using Plate.HtmlViewer;
using Share.EventBindingOrchestrator.Invocation;
using Share.EventBindingOrchestrator.Abstractions;
using Share.EventBindingOrchestrator.Execution;
using TConfig;
using TConfig.ECS.Components;
using UiBackend.Abstractions;
using UiBackend.Html;

namespace FrontEndDriven.ControlInteraction.EventBinding;

/// <summary>ECS 交互事件（控件名 + 事件名 + 载荷；UI 线程统一入队）。</summary>
public sealed record UIInteractionEvent(string ControlName, string EventName, object? Payload = null, int? FunctionTimeoutMs = null, DispatchAck? Ack = null);

/// <summary>
/// 逐事件分发确认单元（E2 修复）：入队方只读取自己这条事件的分发结果，
/// 不再用「最后出队事件」冒充本次 ack（并发/重入下归属错误）。
/// </summary>
public sealed class DispatchAck
{
    private readonly object _gate = new();
    private EventDispatchResult _result;
    private bool _settled;

    public EventDispatchResult? Result
    {
        get
        {
            lock (_gate) return _settled ? _result : null;
        }
    }

    public void Settle(EventDispatchResult result)
    {
        lock (_gate)
        {
            _result = result;
            _settled = true;
        }
    }
}

/// <summary>
/// ECS 事件总线（M3·事件与命令收编 + P3·参数绑定恢复）：实体事件队列 + 分发。
/// 命令 click 与 GUI 人手点击（经 InputCapturePort 采集）统一入队 → 查实体 EventBindingsComponent 订阅
/// → 参数求值（property 显式路径优先 → ECS 状态）→ FunctionCallFacade 执行。
/// 实现 <see cref="IInteractionEventPort"/>（共享层接口）。
/// </summary>
public sealed class EcsEventBus : IInteractionEventPort
{
    private readonly EntityManager _entityManager;
    private readonly IEcsStateAccessor _stateAccessor;
    private readonly ControlPool _controlPool;
    private readonly EntityQueryService _entityQuery;

    // 单消费者可重入派发队列（Modules.EventFramework）：守卫 + 重入入队 + 统一 drain 单源。
    private readonly ReentrantEventDispatchQueue<UIInteractionEvent> _queue = new();

    /// <summary>
    /// 在途分发取消表（Fix·双时钟对齐）：opId → 可取消令牌源。
    /// 命令层（click wait=true）等待超时时经 EventDispatchResult.Cancel 取消，内核 op 经 CallerToken 链接后终止。
    /// </summary>
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _pending = new();

    /// <summary>F4.2：Failed 作用域提供者（缺省 null = 关闭聚合，走既有逐条 EntityNotFound 日志）。</summary>
    private readonly Func<IReadOnlyCollection<string>>? _failedScopeProvider;

    /// <summary>R2：页面区域写者解析（按触发元素的域限定键找拥有该页面的运行时；缺省查注册表）。</summary>
    private readonly Func<string, IPageRegionWriter?> _regionWriterResolver;

    /// <summary>F4.2：本次分发突发中已见的 EntityNotFound 命中计数（首条聚合，后续静默）。</summary>
    private int _entityNotFoundBurst;

    // R3：输出决策去重账随该日志一并删除（每次调用 ≤2 条：启动 + 终态）。

    /// <summary>按钮事件函数默认执行超时（毫秒）；命令 click-wait 的 timeout 经 Enqueue(functionTimeoutMs) 覆盖。权威常量见 <see cref="InteractionDefaults"/>。</summary>
    public const int DefaultFunctionTimeoutMs = InteractionDefaults.DefaultFunctionTimeoutMs;

    public EcsEventBus(
        EntityManager entityManager,
        IEcsStateAccessor stateAccessor,
        ControlPool controlPool,
        EntityQueryService entityQuery,
        Func<IReadOnlyCollection<string>>? failedScopeProvider = null,
        Func<string, IPageRegionWriter?>? regionWriterResolver = null)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _stateAccessor = stateAccessor ?? throw new ArgumentNullException(nameof(stateAccessor));
        _controlPool = controlPool ?? throw new ArgumentNullException(nameof(controlPool));
        _entityQuery = entityQuery ?? throw new ArgumentNullException(nameof(entityQuery));
        _failedScopeProvider = failedScopeProvider;
        _regionWriterResolver = regionWriterResolver ?? PageRegionWriterRegistry.Resolve;
    }

    public int PendingCount => _queue.Count;

    public EventDispatchResult Enqueue(string controlName, string eventName, object? payload = null, int? functionTimeoutMs = null)
    {
        if (string.IsNullOrWhiteSpace(controlName) || string.IsNullOrWhiteSpace(eventName))
            return new EventDispatchResult(EventDispatchOutcome.Ignored);

        // R3：入队日志与分发启动日志重复（启动行已带参数），入队侧不再单记。

        var evt = new UIInteractionEvent(controlName, eventName, payload, functionTimeoutMs, new DispatchAck());
        _queue.Enqueue(evt);

        // 重入保护：分发中再次 Enqueue 只入队（外层分发循环会消费），同步无法确知该事件结果 → Dispatching。
        if (!_queue.TryEnterDrain())
            return new EventDispatchResult(EventDispatchOutcome.Dispatching);

        try
        {
            // 新一轮分发突发：重置聚合计数（F4.2）
            _entityNotFoundBurst = 0;

            // 命令链期望同步语义（click → 函数执行 → 结果）；GUI 采集也即时分发。
            _queue.Drain(e => e.Ack?.Settle(Dispatch(e)));

            // E2：只认本事件的逐事件 ack（原实现返回「最后出队事件」结果，并发下归属错）。
            return evt.Ack?.Result ?? new EventDispatchResult(EventDispatchOutcome.Ignored);
        }
        finally
        {
            _queue.ExitDrain();
        }
    }

    public void DispatchPending()
    {
        if (!_queue.TryEnterDrain()) return;

        try
        {
            _entityNotFoundBurst = 0; // F4.2：新一轮突发重置聚合计数
            _queue.Drain(evt => evt.Ack?.Settle(Dispatch(evt)));
        }
        finally
        {
            _queue.ExitDrain();
        }
    }


    private EventDispatchResult Dispatch(UIInteractionEvent evt)
    {
        var entity = FindEntityByName(evt.ControlName);
        if (!entity.IsValid)
        {
            // F4.2（fail-stop 聚合）：目标作用域处于 Failed 时，把 N 条 EntityNotFound 噪音收敛成首条聚合告警，
            // 错误面从"连带"变"聚合"，不再逐条复读相同根因。
            var failedScopes = _failedScopeProvider?.Invoke();
            if (failedScopes is { Count: > 0 })
            {
                _entityNotFoundBurst++;
                if (_entityNotFoundBurst == 1)
                {
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_scope_failed_aggregate",
                        new
                        {
                            controlName = evt.ControlName,
                            failedScopes = string.Join(",", failedScopes),
                            note = "指向 Failed 作用域的命中已跳过，避免错误面线性放大"
                        });
                }
                return new EventDispatchResult(EventDispatchOutcome.EntityNotFound);
            }

            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_entity_not_found",
                new { controlName = evt.ControlName, eventName = evt.EventName });
            return new EventDispatchResult(EventDispatchOutcome.EntityNotFound);
        }

        if (!_entityManager.TryGetComponent<EventBindingsComponent>(entity, out var bindings)
            || bindings.Bindings is not { Count: > 0 })
        {
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_no_bindings",
                new { controlName = evt.ControlName, eventName = evt.EventName, entityId = entity.Id.ToString() });
            return new EventDispatchResult(EventDispatchOutcome.NoBinding);
        }

        int matched = 0;
        string? matchedFunction = null;
        string? firstParameterFault = null;
        // A5：多绑定同一事件时，完成信号/取消必须覆盖全部绑定，而非只保留最后一个。
        var completionTasks = new List<Task<EventFunctionOutcome>>();
        var cancels = new List<Action>();
        Guid opId = Guid.Empty;
        foreach (var binding in bindings.Bindings)
        {
            if (!string.Equals(binding.EventName, evt.EventName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrWhiteSpace(binding.FunctionName))
                continue;

            matched++;
            matchedFunction = binding.FunctionName;
            var parameters = BuildParameters(binding, evt);
            if (!parameters.Resolved)
            {
                // 参数绑定失败即「该绑定不可执行」：不调用函数（旧实现会用 DefaultValue/空串填平后照跑），
                // 归因写入参数失败日志；若全部绑定都失败，分发结果落 ParameterFault。
                firstParameterFault ??= parameters.FaultReason;
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_parameter_fault",
                    new
                    {
                        controlName = evt.ControlName,
                        eventName = evt.EventName,
                        functionName = binding.FunctionName,
                        target = parameters.FaultTarget,
                        sourceType = (binding.Parameters?.FirstOrDefault(p =>
                            string.Equals(p.Target, parameters.FaultTarget, StringComparison.Ordinal))?.SourceType) ?? "control",
                        reason = parameters.FaultReason
                    });
                continue;
            }

            // 调用关联 ID：一次函数调用的唯一追溯键（贯穿内核/日志）。
            opId = Guid.NewGuid();

            // R3：启动日志已携带参数，原独立 EcsEventBus_Dispatch 行删除（每次调用 ≤2 条：启动 + 终态）。

            // R·框架级反应式等待：每个匹配绑定一个真实完成信号（AsyncOp），随 EventDispatchResult 透出，
            // 供命令层（click wait=true）在函数实际结束时解阻塞——非轮询，替代脚本层 sleep+await+timeout 猜时间窗。
            // 完成信号经 AsyncOp 单一终结（op.Complete），不再依赖「回写成功才 TrySetResult」的隐式耦合（AEF 收编）。
            var completionOp = new AsyncOperation<EventFunctionOutcome>(binding.FunctionName);
            completionTasks.Add(completionOp.Completion);

            // P1·完成信号必须有消费者：GUI 点击不 await 完成信号（fire-and-forget），
            // 若无人消费，失败/写回异常只会留日志、UI 状态位永远停在旧文案。
            // 统一在此挂终态消费者（成功静默 / 失败落专用日志 + 失败原因补写可见状态位）。
            ObserveCompletion(completionOp.Completion, binding, evt, opId);

            // Fix·双时钟对齐：为本次分发建立可取消令牌。命令层等待超时可经返回的 Cancel 提前终止在途函数
            // （CallerToken → 内核 op 链接令牌 → CancellationToken → ClineClient 杀进程树），杜绝孤儿窗口。
            var cts = new CancellationTokenSource();
            _pending[opId] = cts;
            cancels.Add(() => { try { cts.Cancel(); } catch (ObjectDisposedException) { /* 已在完成清理中释放 */ } });

            // 统一经 InvocationKernel 执行（生命周期 + 分类 + 观测），与 GUI/命令同链；
            // 异步分发：结果回写（OutputTarget）与函数执行解耦，异常仅日志不阻断后续事件；
            // 函数执行预算透传（R·等待/执行对齐）：命令层 click-wait 的 timeout 优先，其次绑定级声明（bindings.functionTimeoutMs），
            // 皆缺省才回落框架默认（30s）——分钟级长任务（如 conversation/send agent=cline）须显式声明，否则被预算点终止。
            _ = DispatchFunctionAsync(binding, parameters.Parameters!, evt, completionOp, evt.FunctionTimeoutMs ?? binding.FunctionTimeoutMs, opId, cts);
        }

        if (matched == 0)
        {
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_no_match",
                new
                {
                    controlName = evt.ControlName,
                    eventName = evt.EventName,
                    entityId = entity.Id.ToString(),
                    availableEvents = string.Join(",", bindings.Bindings.Select(b => b.EventName ?? string.Empty))
                });
            return new EventDispatchResult(EventDispatchOutcome.NoBinding);
        }

        // 全部命中绑定都因参数问题不可执行 → 显式 ParameterFault（函数一次都没被调用，不得报 Dispatched）。
        if (completionTasks.Count == 0 && firstParameterFault is not null)
        {
            return new EventDispatchResult(EventDispatchOutcome.ParameterFault, matchedFunction, firstParameterFault);
        }

        // A5：聚合全部绑定——Completion 仅当所有绑定都成功时成功；任一失败即失败（等待方不会被最后一个覆盖）。
        Task<EventFunctionOutcome> completionTask = completionTasks.Count == 1
            ? completionTasks[0]
            : AwaitAllOutcomesAsync(completionTasks);
        Action? cancel = cancels.Count switch
        {
            0 => null,
            1 => cancels[0],
            _ => () => { foreach (var c in cancels) c(); }
        };

        // P4 + R：已送达绑定链并启动函数调用（异步）→ Dispatched，携带真实完成信号供命令层反应式等待；
        // 函数最终成败经 Completion 承载，不在此同步承诺。Cancel 供命令层等待超时时提前终止在途函数。
        return new EventDispatchResult(EventDispatchOutcome.Dispatched, matchedFunction,
            Completion: completionTask, OpId: opId, Cancel: cancel);
    }

    /// <summary>A5：多绑定完成信号聚合——全部结束且全部成功才成功，任一失败返回该失败结果。</summary>
    private static async Task<EventFunctionOutcome> AwaitAllOutcomesAsync(
        IReadOnlyList<Task<EventFunctionOutcome>> tasks)
    {
        var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var outcome in outcomes)
        {
            if (!outcome.Succeeded)
                return outcome;
        }
        return EventFunctionOutcome.Success();
    }

    private async System.Threading.Tasks.Task DispatchFunctionAsync(
        EventBindingComponent binding,
        Dictionary<string, object?> parameters,
        UIInteractionEvent evt,
        AsyncOperation<EventFunctionOutcome>? op = null,
        int? functionTimeoutMs = null,
        Guid opId = default,
        CancellationTokenSource? cts = null)
    {
        // D2：预算单源（InteractionDefaults）；0/负 = 不设绝对上限。
        var budget = (functionTimeoutMs ?? DefaultFunctionTimeoutMs) > 0
            ? (functionTimeoutMs ?? DefaultFunctionTimeoutMs)
            : (int?)null;
        // ERR-3：完成观测单点 —— success（函数返回值）与 landed（输出是否落地）必须同拍可见，
        // 禁只报函数返回值（那会让「渲染失败但写回 Committed」在日志面等价于成功）。
        FunctionCallFacadeResult? result = null;
        bool? landedForLog = null;
        try
        {
            // D1·单入口：GUI/命令事件与脚本 exec 共用 FunctionCallFacade（内核唯一执行体）。
            // 结果携带结构化归因（Outcome）与原始输出（RawOutput），输出落地不退化文本。
            var request = new FunctionCallRequest
            {
                FunctionName = binding.FunctionName,
                Parameters = parameters,
                Source = ToFunctionCallSource(evt.EventName),
                Mode = ExecutionMode.Background,
                TimeoutMs = budget ?? 0,
                OutputTarget = binding.OutputTarget,
                CorrelationId = opId == Guid.Empty ? null : opId,
                // Fix·双时钟对齐：把命令层可取消令牌透传内核 op，命令等待超时可提前终止在途函数。
                CallerToken = cts?.Token
            };

            // 诊断：确认传给内核的预算（函数执行超时预算 = click 的 timeout 或默认值）。
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_start",
                new { opId, controlName = evt.ControlName, eventName = evt.EventName,
                      functionName = binding.FunctionName, budgetMs = budget });

            result = await FunctionCallFacade.ExecuteAsync(request).ConfigureAwait(false);

            // 原始输出（RenderOutput 落地计划）不经文本投影丢失；内核已 await，不再残留 Task 需解包（R8 删除）。
            var effectiveOutput = result.RawOutput;

            // P1：异常降级型 Skip（RenderOutput.Failed）不得伪装成「合法决策 → 成功」。
            // 真·合法跳过（Skip/NoChange/Fingerprint）仍走下方 Info 分支，两者按 SkipReason 区分。
            if (result.IsSuccess && effectiveOutput is RenderOutput { IsFailure: true } failedOutput)
            {
                var reason = $"输出产出失败（已降级为 Skip）：{failedOutput.Failure}";
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_failed",
                    new
                    {
                        opId,
                        controlName = evt.ControlName,
                        eventName = evt.EventName,
                        functionName = binding.FunctionName,
                        stage = "OutputProduce",
                        outputTarget = binding.OutputTarget,
                        skipReason = failedOutput.SkipReason.ToString(),
                        error = failedOutput.Failure
                    });
                op?.Complete(new EventFunctionOutcome(false, EventFunctionResultKind.OutputWriteFault, reason));
                return;
            }

            // 落地判据单点：目标是否可落地统一由 PageWriteRouting 裁决（此处不再重复判 output 是否为空）。
            if (result.IsSuccess && effectiveOutput != null)
            {
                var (landed, writeError) = await TryLandOutputAsync(binding, effectiveOutput, opId, evt).ConfigureAwait(false);
                landedForLog = landed;

                // P1·写回重投单源：物理投影须封送 UI 线程，UI 泵被同步阶段（如引擎 d3d11-device 6.8s）独占时
                // 必在封送预算内超时 ⇒ 状态位永远停在旧文案。覆盖式写（非计划/非追加）在泵恢复后重投一次即可落地，
                // 幂等且无需在每个调用点各自重试；计划/追加语义不重投（避免重复落地）。
                if (!landed && CanRetryOverwrite(binding, effectiveOutput))
                {
                    await Task.Delay(MarshalRetryDelayMs).ConfigureAwait(false);
                    var (retryLanded, retryError) = await TryLandOutputAsync(binding, effectiveOutput, opId, evt).ConfigureAwait(false);
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_retried",
                        new
                        {
                            opId,
                            controlName = evt.ControlName,
                            functionName = binding.FunctionName,
                            outputTarget = binding.OutputTarget,
                            waitMs = MarshalRetryDelayMs,
                            landed = retryLanded,
                            firstError = writeError,
                            retryError
                        });
                    landed = retryLanded;
                    landedForLog = landed;
                    writeError ??= retryError;
                }

                // P1·启动推进中（Host 的 UiBlockBudgetHintMs > 0）：UI 线程正被单阶段长阻塞占用，
                // 单次封送失败不得直接判 OutputWriteFault（否则状态框卡死）。
                // 但「未落地」也**不是成功**：Completion 落 OutputDeferred 第三态，命令层显式选择接受或判红，
                // 不再用 EventFunctionOutcome.Success() 把「输出没写进去」伪装成成功。
                if (!landed && UiThreadMarshaler.BudgetHintMs > 0)
                {
                    var deferredReason = writeError is { Length: > 0 }
                        ? $"输出未落地（UI 泵占用中，预算 {UiThreadMarshaler.BudgetHintMs}ms，已接受延迟）：{writeError}"
                        : $"输出未落地（UI 泵占用中，预算 {UiThreadMarshaler.BudgetHintMs}ms，已接受延迟）";
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_deferred",
                        new
                        {
                            opId,
                            controlName = evt.ControlName,
                            functionName = binding.FunctionName,
                            stage = "OutputWrite",
                            outputTarget = binding.OutputTarget,
                            uiBlockBudgetHintMs = UiThreadMarshaler.BudgetHintMs,
                            marshalBudgetMs = UiThreadMarshaler.MarshalGiveUpAfterMs,
                            attempts = 2,
                            error = writeError
                        });
                    op?.Complete(EventFunctionOutcome.Deferred(deferredReason));
                    return;
                }

                if (!landed)
                {
                    // A2：函数成功但输出落地失败 → 整体不得报成功（此前一律 Success，写回失败被伪装成成功）。
                    // P1：错误面必须带真实原因（封送超时/投影失败），不得用笼统文案盖掉根因。
                    var error = writeError is { Length: > 0 }
                        ? $"输出落地失败：{writeError}"
                        : "输出落地失败：目标被拒绝/无写者/计划执行失败（详见 EcsEventBus_Dispatch_output_* 日志）";
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_failed",
                        new
                        {
                            opId,
                            controlName = evt.ControlName,
                            functionName = binding.FunctionName,
                            stage = "OutputWrite",
                            outputTarget = binding.OutputTarget,
                            error
                        });
                    op?.Complete(new EventFunctionOutcome(false, EventFunctionResultKind.OutputWriteFault, error));
                    return;
                }

                op?.Complete(EventFunctionOutcome.Success());
            }
            else if (!result.IsSuccess)
            {
                // 完成信号未落定归因：内核返回 SignalLost（EndPhase 非终态）时，工作流已完成但「函数调用」层信号缺失——
                // 专用日志使「工作流完成但函数调用未落定」一眼可辨（区别于普通函数失败，M6 可观测性）。
                if (result.Outcome == InvocationOutcome.SignalLost)
                {
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_signal_lost",
                        new
                        {
                            opId,
                            controlName = evt.ControlName,
                            eventName = evt.EventName,
                            functionName = binding.FunctionName,
                            outcome = result.Outcome.ToString(),
                            error = result.ErrorMessage ?? "完成信号未落定",
                            elapsedMs = result.ElapsedMs
                        });
                }
                // 失败显式告警：带 opId + 归因分类（FunctionFault / FrameworkTimedOut / FrameworkIdleHung / Cancelled）
                // + 本次预算与处置提示（终态行自带因与下一步，避免「只报超时不给因」）。
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_function_failed",
                    new
                    {
                        opId,
                        controlName = evt.ControlName,
                        eventName = evt.EventName,
                        functionName = binding.FunctionName,
                        outcome = result.Outcome.ToString(),
                        budgetMs = budget,
                        error = result.ErrorMessage ?? "未知错误（函数未注册或执行失败）",
                        hint = BudgetHint(result.Outcome)
                    });
                op?.Complete(new EventFunctionOutcome(false, ToKind(result.Outcome), result.ErrorMessage));
            }
            else
            {
                // 成功但无输出目标/输出为空：命令仍视为完成（成功），等待方解阻塞。
                // 输出联动断点告警：显式 Skip（不写）与真无输出可区分（Skip 是合法决策，不是断点）。
                if (!string.IsNullOrWhiteSpace(binding.OutputTarget))
                {
                    if (result.RawOutput is RenderOutput { IsSkip: true })
                    {
                        FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_skip",
                            new
                            {
                                opId,
                                controlName = evt.ControlName,
                                functionName = binding.FunctionName,
                                outputTarget = binding.OutputTarget,
                            });
                    }
                    else
                    {
                        FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_empty",
                            new
                            {
                                opId,
                                controlName = evt.ControlName,
                                functionName = binding.FunctionName,
                                outputTarget = binding.OutputTarget,
                                outputType = result.RawOutput?.GetType().Name ?? "(null)"
                            });
                    }
                }
                op?.Complete(EventFunctionOutcome.Success());
            }

        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_function_failed",
                new
                {
                    opId,
                    controlName = evt.ControlName,
                    eventName = evt.EventName,
                    functionName = binding.FunctionName,
                    stage = "Invoke",
                    outcome = "FrameworkFault",
                    budgetMs = budget,
                    error = ex.Message,
                    hint = string.Empty
                });
            op?.Complete(new EventFunctionOutcome(false, EventFunctionResultKind.FrameworkFault, ex.Message));
        }
        finally
        {
            // 完成观测单点（与 EcsEventBus_Dispatch_start 闭合）：成功/失败/超时/取消/落地失败全部经此一行，
            // landed 与 success 同拍 ⇒ 「函数成功但输出未落地」不再只能从旁路日志推断（ERR-3）。
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_completed",
                new
                {
                    opId,
                    controlName = evt.ControlName,
                    eventName = evt.EventName,
                    functionName = binding.FunctionName,
                    success = result?.IsSuccess ?? false,
                    outcome = result?.Outcome.ToString() ?? "FrameworkFault",
                    elapsedMs = result?.ElapsedMs ?? 0,
                    landed = landedForLog,
                });
            // Fix·双时钟对齐：分发完成（成功/失败/超时/取消）后释放取消令牌，避免内存与句柄泄漏。
            if (cts != null)
            {
                _pending.TryRemove(opId, out _);
                cts.Dispose();
            }
            // 完成信号 AsyncOp 已终结（op.Complete），释放资源（已终结则 Dispose 不会取消）。
            op?.Dispose();
        }
    }

    /// <summary>
    /// 输出回写（单一裁决点）：按绑定的 outputMode 选择写语义。
    /// append（终端/日志型目标）= 追加一行累积（<see cref="IEcsStateAccessor.AppendValue"/>）；
    /// 其余（缺省 replace）= 覆盖写。语义取值权威见 <see cref="TConfig.OutputWriteModes"/>。
    /// </summary>
    private bool WriteOutput(EventBindingComponent binding, string target, string? text, Guid opId, UIInteractionEvent evt)
    {
        // E10/D10：文本回写唯一经 OutputTargetWriter（写语义由 outputMode 声明），本类不再直呼写方法。
        // A2：写失败必须回传 false（供输出落地判失败），不再静默当成成功。
        if (!OutputTargetWriter.Write(_stateAccessor, target, text, binding.OutputMode))
            return false;

        if (string.Equals(binding.OutputMode, TConfig.OutputWriteModes.Append, StringComparison.OrdinalIgnoreCase))
        {
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_appended",
                new { opId, controlName = evt.ControlName, functionName = binding.FunctionName, outputTarget = binding.OutputTarget });
        }

        return true;
    }

    /// <summary>P1：封送超时重投的等待预算（毫秒）——等 UI 泵从同步阶段（如引擎设备初始化）恢复。</summary>
    private const int MarshalRetryDelayMs = 2000;

    /// <summary>
    /// 输出落地（带失败原因）：把「异常」与「返回 false」统一成 <c>(landed, reason)</c>，
    /// 供上层把真实原因带进失败终态/重投判据，而不是用笼统文案覆盖根因。
    /// </summary>
    private async Task<(bool Landed, string? Error)> TryLandOutputAsync(
        EventBindingComponent binding, object effectiveOutput, Guid opId, UIInteractionEvent evt)
    {
        try
        {
            return (await WriteOutputLandingAsync(binding, effectiveOutput, opId, evt).ConfigureAwait(false), null);
        }
        catch (Exception ex)
        {
            // E5：写回阶段异常不得归因为函数错（阶段化归因）。
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// P1：写回重投的单一判据——只有覆盖式文本写才可重投（幂等）：
    /// 有目标、产物非计划（计划可能非幂等）、输出语义非 append（避免重复追加）。
    /// </summary>
    private static bool CanRetryOverwrite(EventBindingComponent binding, object effectiveOutput)
    {
        if (string.IsNullOrWhiteSpace(binding.OutputTarget)) return false;
        if (effectiveOutput is RenderOutput { HasPlan: true }) return false;
        return !string.Equals(binding.OutputMode, TConfig.OutputWriteModes.Append, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// P1·完成信号消费者（单源挂载）：GUI 点击返回的完成信号原先无人等待，异常/写回失败被静默吞掉。
    /// 成功静默；失败落专用日志，并在绑定声明的「可见控件状态位」上补写失败原因（写回超时同样可见），
    /// 不改变命令层（click wait=true）对同一完成信号的既有等待语义。
    /// </summary>
    private void ObserveCompletion(Task<EventFunctionOutcome> completion, EventBindingComponent binding, UIInteractionEvent evt, Guid opId)
        => _ = ObserveCompletionAsync(completion, binding, evt, opId);

    private async Task ObserveCompletionAsync(Task<EventFunctionOutcome> completion, EventBindingComponent binding, UIInteractionEvent evt, Guid opId)
    {
        EventFunctionOutcome outcome;
        try
        {
            outcome = await completion.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            outcome = new EventFunctionOutcome(false, EventFunctionResultKind.FrameworkFault, ex.Message);
        }

        if (outcome.Succeeded) return;

        FrontEndDrivenLog.Log("EcsEventBus_Dispatch_completion_consumed",
            new
            {
                opId,
                controlName = evt.ControlName,
                eventName = evt.EventName,
                functionName = binding.FunctionName,
                kind = outcome.Kind.ToString(),
                error = outcome.Error,
                outputTarget = binding.OutputTarget
            });

        // 失败可见化：只补写「可见控件」状态位；区域/页面运行时目标的内容由区域写者自述，不在此覆盖。
        if (string.IsNullOrWhiteSpace(binding.OutputTarget)) return;
        var disposition = PageWriteRouting.Resolve(binding.OutputTarget, _regionWriterResolver(evt.ControlName)?.Regions);
        if (!disposition.IsControl) return;

        await PublishFailureStatusAsync(disposition.Target, outcome, opId).ConfigureAwait(false);
    }

    /// <summary>
    /// 失败原因落到可见状态位（有界重试）：UI 泵被同步阶段占用时首次封送可能超时，
    /// 宿主恢复后即可落地；三次仍失败则落 <c>EcsEventBus_Dispatch_failure_status_unlanded</c>，不静默。
    /// </summary>
    private async Task PublishFailureStatusAsync(string target, EventFunctionOutcome outcome, Guid opId)
    {
        var text = $"执行失败（{outcome.Kind}）：{outcome.Error}";
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (_stateAccessor.SetValue(target, text))
            {
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_failure_status_landed",
                    new { opId, target, attempt, kind = outcome.Kind.ToString() });
                return;
            }

            await Task.Delay(MarshalRetryDelayMs / 2).ConfigureAwait(false);
        }

        FrontEndDrivenLog.Log("EcsEventBus_Dispatch_failure_status_unlanded",
            new
            {
                opId,
                target,
                kind = outcome.Kind.ToString(),
                text,
                note = "状态位补写 3 次仍失败；根因见 UiThreadMarshaler_timeout / EcsStateAccessor_SetValue_projection_failed"
            });
    }

    /// <summary>输出落地（单写落地 B3）：<see cref="RenderOutput"/> 携带写回计划且目标为 <see cref="HtmlViewer"/> 时，
    /// 经其计划执行器落地（替代对 ToString 的静默丢弃，空串不写）；否则按 outputMode 文本回写（原有语义）。
    /// 无法落地/执行异常 → 显式告警（不静默），随后回退文本写（空则跳过）。
    /// A2：返回 true=已落地或本就不需要落地（纯文本无目标/Skip），false=本应落地但失败——
    /// 调用方据此把「输出落地失败」显式判为失败，不再 Success。
    /// </summary>
    private async Task<bool> WriteOutputLandingAsync(EventBindingComponent binding, object effectiveOutput, Guid opId, UIInteractionEvent evt)
    {
        var hasPlan = effectiveOutput is RenderOutput { HasPlan: true };
        var regionWriter = _regionWriterResolver(evt.ControlName);
        // 目标裁决单点（PageWriteRouting）：是否可落地、落到控件/区域/页面运行时，全部在此判定，调用方不再重复判空。
        var disposition = PageWriteRouting.Resolve(
            binding.OutputTarget,
            regionWriter?.Regions,
            hasSelfDescribingPlan: hasPlan,
            pageRuntimeAvailable: regionWriter is not null);

        if (disposition.IsRejected)
        {
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_region_rejected",
                new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                      outputTarget = binding.OutputTarget, region = disposition.RegionKey, reason = disposition.Reason,
                      declared = regionWriter?.Regions?.Keys });
            return false;
        }

        if (disposition.IsUnlandable)
        {
            // 计划产物被丢弃 = 真问题（Warning）；纯文本无目标 = 声明常态（Debug，不刷屏）。
            if (hasPlan)
            {
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_unresolved",
                    new { opId, controlName = evt.ControlName, functionName = binding.FunctionName, reason = disposition.Reason });
                return false;
            }

            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_no_target",
                new { opId, controlName = evt.ControlName, functionName = binding.FunctionName, outputType = effectiveOutput.GetType().Name });
            return true;
        }

        if (disposition.IsPageRuntime)
        {
            // 未声明 output 但产物是自描述计划：交由触发元素所属页面运行时的单写者落地。
            var pagePlan = ((RenderOutput)effectiveOutput).Plan!;
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_plan_via_page",
                new
                {
                    opId,
                    controlName = evt.ControlName,
                    functionName = binding.FunctionName,
                    planKind = pagePlan.Kind.ToString(),
                    targets = pagePlan.Targets.Count
                });

            try
            {
                var pageResult = await regionWriter!.ExecutePlanAsync(pagePlan, opId.ToString("N")).ConfigureAwait(false);
                if (UiLandingVerdictRule.IsLanded(pageResult))
                {
                    return true;
                }

                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_plan_unlanded",
                    new
                    {
                        opId,
                        controlName = evt.ControlName,
                        functionName = binding.FunctionName,
                        outputTarget = "(缺省→页面运行时)",
                        targetType = regionWriter!.GetType().Name,
                        executorPresent = true,
                        planKind = pagePlan.Kind.ToString(),
                        error = ResultReason(pageResult)
                    });
                return false;
            }
            catch (Exception ex)
            {
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_plan_unlanded",
                    new
                    {
                        opId,
                        controlName = evt.ControlName,
                        functionName = binding.FunctionName,
                        outputTarget = "(缺省→页面运行时)",
                        targetType = regionWriter!.GetType().Name,
                        executorPresent = true,
                        planKind = pagePlan.Kind.ToString(),
                        error = ex.Message
                    });
                return false;
            }
        }
        if (effectiveOutput is RenderOutput { HasPlan: true } planOutput)
        {
            var plan = planOutput.Plan!;
            if (disposition.IsRegion)
            {
                if (regionWriter is null)
                {
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_region_rejected",
                        new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                              outputTarget = binding.OutputTarget, reason = "无区域写者（页面运行时未装配）" });
                    return false;
                }

                try
                {
                    var regionResult = await regionWriter.ExecutePlanAsync(plan, opId.ToString("N")).ConfigureAwait(false);
                    // C4：裁决单点（UiLandingVerdictRule）；本层不再用 Status 枚举自判。
                    if (UiLandingVerdictRule.IsLanded(regionResult))
                    {
                        return true;
                    }

                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_plan_unlanded",
                        new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                              outputTarget = binding.OutputTarget, planKind = plan.Kind.ToString(),
                              error = ResultReason(regionResult) });
                    return false;
                }
                catch (Exception ex)
                {
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_plan_unlanded",
                        new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                              outputTarget = binding.OutputTarget, planKind = plan.Kind.ToString(), error = ex.Message });
                    return false;
                }
            }

            var planTarget = disposition.Target;
            if (_controlPool.GetControl(planTarget) is HtmlViewer hv && hv.RenderPlanExecutor is { } executor)
            {
                try
                {
                    await executor(plan).ConfigureAwait(false);
                    return true;
                }
                catch (Exception ex)
                {
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_plan_unlanded",
                        new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                              outputTarget = planTarget, error = ex.Message });
                    return false;
                }
            }
            else
            {
                var targetControl = _controlPool.GetControl(planTarget);
                var pageViewer = targetControl as HtmlViewer;
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_plan_unlanded",
                    new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                          outputTarget = planTarget, targetType = targetControl?.GetType().Name ?? "(null)",
                          executorPresent = pageViewer?.RenderPlanExecutor is not null,
                          planKind = plan.Kind.ToString(), error = "目标非 HtmlViewer 或未装配计划执行器" });

                if (pageViewer is not null
                    && plan.Kind == UiWriteKind.FullDocument
                    && plan.Targets.Count > 0
                    && plan.Targets[0].Payload is string fallbackHtml
                    && !string.IsNullOrWhiteSpace(fallbackHtml))
                {
                    try
                    {
                        await pageViewer.WriteContentAsync(fallbackHtml).ConfigureAwait(false);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_plan_unlanded",
                            new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                                  outputTarget = planTarget, fallback = "WriteContentAsync", error = ex.Message });
                    }
                }
                return false;
            }
        }

        if (disposition.IsRegion)
        {
            var text = OutputLanding.Classify(effectiveOutput).Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                if (effectiveOutput is RenderOutput { IsSkip: true } skipped)
                {
                    // P1：合法跳过也带原因（尽力归因；None = 旧式未声明原因的显式 Skip）。
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_skip",
                        new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                              outputTarget = binding.OutputTarget, skipReason = skipped.SkipReason.ToString() });
                }
                else
                {
                    FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_empty",
                        new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                              outputTarget = binding.OutputTarget, outputType = effectiveOutput?.GetType().Name ?? "(null)" });
                }
                return true;
            }

            if (regionWriter is null)
            {
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_region_rejected",
                    new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                          outputTarget = binding.OutputTarget, reason = "无区域写者（页面运行时未装配）" });
                return false;
            }

            var append = regionWriter.IsStreamRegion(disposition.RegionKey!)
                         || string.Equals(binding.OutputMode, TConfig.OutputWriteModes.Append, StringComparison.OrdinalIgnoreCase);
            try
            {
                var write = await regionWriter.WriteRegionAsync(disposition.RegionKey!, text, append, opId.ToString("N")).ConfigureAwait(false);
                // C4：区域写落地也必须消费结果（此前不看 write.Status 一律 return true ⇒ 失败被伪装成功）。
                var regionVerdict = UiLandingVerdictRule.From(write);
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_region_written",
                    new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                          region = disposition.RegionKey, append, status = write.Status.ToString(), verdict = regionVerdict.ToString() });
                return regionVerdict == UiLandingVerdict.Applied;
            }
            catch (Exception ex)
            {
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_region_failed",
                    new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                          region = disposition.RegionKey, error = ex.Message });
                return false;
            }
        }

        // 类型归一单点（与 exec/init 通道同一分类器）：禁各自 ToString() 兜底。
        var payload = OutputLanding.Classify(effectiveOutput);
        if (payload.Kind == OutputKind.Empty)
        {
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_empty",
                new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                      outputTarget = binding.OutputTarget, outputType = effectiveOutput?.GetType().Name ?? "(null)" });
            return true;
        }

        if (payload.Kind == OutputKind.Unsupported)
        {
            // 非文本产物落在纯文本出口：不写并判未落地（原 ToString 兜底会写出类型名，等于伪造输出）。
            FrontEndDrivenLog.Log("EcsEventBus_Dispatch_output_empty",
                new { opId, controlName = evt.ControlName, functionName = binding.FunctionName,
                      outputTarget = binding.OutputTarget, outputType = effectiveOutput?.GetType().Name ?? "(null)" });
            return false;
        }

        return WriteOutput(binding, disposition.Target, payload.Text!, opId, evt);
    }

    /// <summary>
    /// 失败原因（可诊断）：优先枚举态 + 失败目标/异常/键冲突，避免只剩一条 "success=true"。
    /// 裁决口径唯一 = <see cref="UiLandingVerdictRule"/>（本层不再持有第二套 success 判定）。
    /// </summary>
    private static string ResultReason(UiWriteResult result)
        => $"verdict={UiLandingVerdictRule.From(result)}; status={result.Status}"
           + (result.FailedTargets is { Count: > 0 } ? $"; failed=[{string.Join(",", result.FailedTargets)}]" : string.Empty)
           + (result.Conflicts is { Count: > 0 } ? $"; conflicts=[{string.Join(";", result.Conflicts)}]" : string.Empty)
           + (result.Anomalies is { Count: > 0 } ? $"; anomalies=[{string.Join(";", result.Anomalies)}]" : string.Empty);

    /// <summary>
    /// GUI 事件名 → 函数调用来源（E6 修复：不再恒归 ButtonClick）。
    /// 来源词表唯一为 <see cref="FunctionCallSource"/>，未列出的事件名显式归 Other（并保留 eventName 于日志）。
    /// </summary>
    private static FunctionCallSource ToFunctionCallSource(string eventName) => eventName?.ToLowerInvariant() switch
    {
        "click" or "doubleclick" => FunctionCallSource.ButtonClick,
        "message" => FunctionCallSource.ExternalPort,
        _ => FunctionCallSource.Other
    };

    private static EventFunctionResultKind ToKind(InvocationOutcome outcome) => outcome switch
    {
        InvocationOutcome.Completed => EventFunctionResultKind.Succeeded,
        InvocationOutcome.FunctionFault => EventFunctionResultKind.FunctionFault,
        InvocationOutcome.FrameworkTimedOut => EventFunctionResultKind.FrameworkTimedOut,
        InvocationOutcome.FrameworkFault => EventFunctionResultKind.FrameworkFault,
        InvocationOutcome.FrameworkIdleHung => EventFunctionResultKind.FrameworkIdleHung,
        InvocationOutcome.ReconcileFault => EventFunctionResultKind.ReconcileFault,
        InvocationOutcome.Cancelled => EventFunctionResultKind.Cancelled,
        _ => EventFunctionResultKind.SignalLost
    };

    /// <summary>预算类失败的处置提示（随失败终态行落一条，避免只报「超时」不给因/不给下一步）。</summary>
    private static string BudgetHint(InvocationOutcome outcome) => outcome switch
    {
        InvocationOutcome.FrameworkTimedOut =>
            "长任务（LLM/cline 多轮工具循环）请提高该绑定的 functionTimeoutMs，或以脚本 exec 的 timeout 驱动",
        InvocationOutcome.FrameworkIdleHung =>
            "函数在预算内无输出心跳；检查下游是否挂起（命令层取消令牌已链接至内核 op）",
        InvocationOutcome.Cancelled => "调用方取消（外部令牌）",
        _ => string.Empty
    };

    /// <summary>参数绑定结果：解析成功给出参数字典；失败给出目标名 + 原因（调用方据此不执行函数并显式归因）。</summary>
    private readonly record struct ParameterBindingOutcome(
        Dictionary<string, object?>? Parameters,
        string? FaultTarget,
        string? FaultReason)
    {
        public bool Resolved => Parameters is not null;

        public static ParameterBindingOutcome Ok(Dictionary<string, object?> parameters) =>
            new(parameters, null, null);

        public static ParameterBindingOutcome Fault(string target, string reason) =>
            new(null, target, reason);
    }

    /// <summary>
    /// 参数求值（M3·读控件值，替代 ParameterBinder 物理控件反射）：
    /// sourceType=literal → 原义；sourceType=control（默认）→ EcsStateAccessor.GetLiveValue(source)（物理当前真值优先）；
    /// 无参数 → value=payload/控件实时值。
    /// <para>失败即结果：未知 sourceType / 声明的源控件不存在 / 必填无值 一律返回 Fault，绝不退化成「按 control 猜测」或空串，
    /// 由调用方跳过函数调用并返回 <see cref="EventDispatchOutcome.ParameterFault"/>。</para>
    /// </summary>
    private ParameterBindingOutcome BuildParameters(EventBindingComponent binding, UIInteractionEvent evt)
    {
        if (binding.Parameters is not { Length: > 0 } parameters)
        {
            return ParameterBindingOutcome.Ok(new Dictionary<string, object?>
            {
                ["value"] = evt.Payload ?? _stateAccessor.GetLiveValue(evt.ControlName) ?? string.Empty
            });
        }

        const string AcceptedSourceTypes = "literal,control,eventPayload";
        var result = new Dictionary<string, object?>(parameters.Length);
        for (int i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            var rawSourceType = p.SourceType;
            var sourceType = string.IsNullOrWhiteSpace(rawSourceType) ? "control" : rawSourceType.Trim();
            var sourceName = p.Source ?? string.Empty;
            var targetName = p.Target ?? (string.IsNullOrEmpty(sourceName) ? $"param{i}" : sourceName);

            object? value;
            if (string.Equals(sourceType, "literal", StringComparison.OrdinalIgnoreCase))
            {
                value = sourceName;
            }
            else if (string.Equals(sourceType, "eventPayload", StringComparison.OrdinalIgnoreCase))
            {
                // 通用事件负载（泛型能力）：优先取本事件的 EventArgs payload，支持 property 从负载对象取嵌套属性
                // （如 treeview beforeexpand 的 TreeViewCancelEventArgs.Node.Tag → 展开节点 id）。
                // 兼容存量 htmlviewer 消息桥：其负载权威在 HtmlViewer.LastMessagePayloadJson（postMessage 原始 JSON），
                // 当本事件未携带 payload 时回落读取该控件最后一次消息。
                var src = string.IsNullOrEmpty(sourceName) ? evt.ControlName : sourceName;
                object? payload = evt.Payload;
                if (payload == null)
                {
                    var srcEntity = FindEntityByName(src);
                    var srcControl = srcEntity.IsValid ? _controlPool.GetControl(srcEntity) : null;
                    var payloadText = (srcControl as HtmlViewer)?.LastMessagePayloadJson;
                    payload = payloadText;
                }

                if (payload != null && !string.IsNullOrWhiteSpace(p.Property))
                {
                    value = PropertyPathResolver.ReadNestedProperty(payload, p.Property);
                }
                else
                {
                    value = payload;
                }
            }
            else if (!string.Equals(sourceType, "control", StringComparison.OrdinalIgnoreCase))
            {
                // 旧行为：任何未知 sourceType 一律当 control（拼错也照样执行）——这正是「静默走错分支」的根因。
                FrontEndDrivenLog.Log("EcsEventBus_Dispatch_source_type_unknown",
                    new
                    {
                        controlName = evt.ControlName,
                        eventName = evt.EventName,
                        target = targetName,
                        sourceType = rawSourceType,
                        accepted = AcceptedSourceTypes
                    });
                return ParameterBindingOutcome.Fault(targetName,
                    $"未知 sourceType「{rawSourceType}」（合法值：{AcceptedSourceTypes}）");
            }
            else if (string.IsNullOrEmpty(sourceName))
            {
                // 无显式 source 的 control 参数：读触发控件自身当前值（实时真值，与 GetLiveValue 语义一致）
                value = evt.Payload ?? _stateAccessor.GetLiveValue(evt.ControlName) ?? string.Empty;
            }
            else
            {
                // 交互分发实时真值读：sourceType=control 以物理控件当前值（值语义契约）为权威，
                // 避免空值/过期 ECS 状态遮蔽用户当前选择（如下拉框已选但 ECS 未回灌/为空）。
                // ECS 真源读（GetValue）仍服务 get 命令/脚本回读（set 历史优先）——两条读语义分离（GetLiveValue vs GetValue）。
                // property 显式路径（如 SelectedItems.0.Tag）仅作实时读仍为空时的嵌套属性物理兜底。
                var sourceEntity = FindEntityByName(sourceName);
                if (!sourceEntity.IsValid)
                {
                    FrontEndDrivenLog.Log("EcsEventBus_Parameter_source_missing",
                        new
                        {
                            controlName = evt.ControlName,
                            eventName = evt.EventName,
                            functionName = binding.FunctionName,
                            sourceName,
                            targetName
                        });
                    return ParameterBindingOutcome.Fault(targetName,
                        $"参数源控件「{sourceName}」在 ECS 中不存在");
                }

                value = _stateAccessor.GetLiveValue(sourceName);

                if (value == null && !string.IsNullOrWhiteSpace(p.Property))
                {
                    var sourceControl = _controlPool.GetControl(sourceEntity);
                    if (sourceControl != null)
                    {
                        value = PropertyPathResolver.ReadNestedProperty(sourceControl, p.Property);
                    }
                }

                // E-20②：此处不得把 null 提前归一为 ""——否则下方「源缺失 → 使用 DefaultValue」分支永不可达，
                // 绑定声明的默认参数全部被空串覆盖。
            }

            // 必填无值 → 失败（不调用函数）；可选参数才允许声明的 DefaultValue/空串兜底。
            if (value == null && p.Required)
            {
                return ParameterBindingOutcome.Fault(targetName,
                    string.IsNullOrEmpty(sourceName)
                        ? $"必填参数「{targetName}」无值"
                        : $"必填参数「{targetName}」无值（源「{sourceName}」为空）");
            }

            if (value == null && p.DefaultValue != null)
                value = p.DefaultValue;

            result[targetName] = value ?? string.Empty;
        }

        return ParameterBindingOutcome.Ok(result);
    }

    private Entity FindEntityByName(string controlName)
        // 事件分发是「按当前作用域执行」的写操作：跨 scope 回退会把点击落到另一个同名控件上（串扰），
        // 故此处显式 Strict——未命中即 EntityNotFound（并记录 scope_mismatch 诊断），不再静默回退全局。
        => EntityLookup.FindByName(_entityQuery, controlName, ScopeMatchPolicy.Strict);
}
