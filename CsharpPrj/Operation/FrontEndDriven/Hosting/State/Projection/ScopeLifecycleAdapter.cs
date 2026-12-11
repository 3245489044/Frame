using System.Text.Json;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.WinFormsAbstractions;
using FrontEndDriven.Container;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Eventing;
using FrontEndDriven.Gate;
using FrontEndDriven.Lifecycle;
using FrontEndDriven.Pipeline;
using FrontEndDriven.Validation;
using Modules.Threading;
using Modules.Threading.Settlement;
using Share.StateManagement;
using TConfig;
using TConfig.Abstractions;
using ScopeLoadResult = Share.StateManagement.LoadResult;

namespace FrontEndDriven.State.Projection;

/// <summary>
/// 作用域生命周期 Provider：组合 ScopeLifecycleStateMachine（状态转移，Operation 层纯逻辑）
/// + FrontEndDriven 渲染段（原 EcsGate.DoLoadAndRender 收敛于此）。
/// LoadAsync 协议：幂等短路（R6）→ Loading → 渲染委托（宿主解析→配置加载→UI 线程 EcsGate 原子渲染）
/// → RootAttached 置 MarkMounted（R5 唯一写入点）→ Loaded/Failed；afterLoad 失败时回滚该挂载标记再落 Failed。
/// </summary>
public sealed class ScopeLifecycleAdapter : IScopeLifecycle
{
    private readonly ScopeLifecycleStateMachine _machine;
    private readonly EcsGate _gate;
    private readonly IUIDispatcher _uiDispatcher;
    private readonly Func<string, Task<UIConfiguration?>> _configLoader;
    private readonly IContainerLifecycle _containers;
    private readonly ICompositionLifecycle _composition;
    private readonly HostMountService _hostMount;
    private readonly EventPlatform? _platform;

    /// <summary>
    /// ⑦ afterLoad（OnAfterLoad / initCommands）**整批**等待上界。
    /// <para>取值依据（批 2 阶梯）：单条预算 <see cref="UiTimeouts.AfterLoadCap"/>(35s) 由执行器逐条收紧，
    /// 整批 <see cref="UiTimeouts.AfterLoadBatchCap"/>(40s) 是本处上界，判卡 <see cref="UiTimeouts.CommandHang"/>(45s) 必须更晚——
    /// 三者同步则真实原因与外层归因在同刻竞争（UI-1 病灶）；本处还留 <see cref="LoadBudget.CancelLead"/> 先行取消。</para>
    /// </summary>
    private readonly TimeSpan _afterLoadBudget;

    public ScopeLifecycleAdapter(
        EcsGate gate,
        IUIDispatcher uiDispatcher,
        Func<string, Task<UIConfiguration?>> configLoader,
        ICompositionLifecycle composition,
        IContainerLifecycle containers,
        HostMountService hostMount,
        EventPlatform? platform = null,
        TimeSpan? afterLoadBudget = null)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _configLoader = configLoader ?? throw new ArgumentNullException(nameof(configLoader));
        _composition = composition ?? throw new ArgumentNullException(nameof(composition));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _hostMount = hostMount ?? throw new ArgumentNullException(nameof(hostMount));
        _platform = platform;

        var budget = afterLoadBudget ?? UiTimeouts.AfterLoadBatchCap;
        if (budget <= LoadBudget.CancelLead)
            throw new ArgumentOutOfRangeException(nameof(afterLoadBudget), "afterLoad 上界必须大于取消先行量（无上界会让 Loading 永久停住）");
        _afterLoadBudget = budget;

        _machine = new ScopeLifecycleStateMachine(
            renderDelegate: RenderAsync,
            destroyDelegate: DestroyScope);
    }

    /// <summary>
    /// M6·销毁单路径事件发布（方案 §四 R5 M6）：状态机销毁路径与 EcsGate.DestroyScopeAsync 语义等价——
    /// 发布 Destroying → ScopeDestroyed（composition 销毁实体，StateCenter 单一路径，绝不 Dispose）→ 发布 Destroyed。
    /// 销毁事件唯一来源 = 状态机销毁路径（重载 scope 时状态机记录 Destroying→Destroyed 过渡，事件发布一并完成）。
    /// </summary>
    private void DestroyScope(string scope)
    {
        var platform = _platform;
        platform?.Publish(PlatformEvent.Destroying(scope));

        // 销毁出口上收单一实现（与 EcsGate / RenderTransaction 同一路径）。
        CompositionTeardown.DestroyScope(_composition, scope);

        platform?.Publish(PlatformEvent.Destroyed(scope));
    }

    // ── IScopeLifecycle：委托状态机 ──

    public Task<ScopeLoadResult> LoadAsync(string scope, string configPath, bool forceReload = false, CancellationToken cancellationToken = default)
        => _machine.LoadAsync(scope, configPath, forceReload, cancellationToken);

    public Task DestroyAsync(string scope)
        => _machine.DestroyAsync(scope);

    public ScopeLifecycleInfo? GetState(string scope)
        => _machine.GetState(scope);

    public IReadOnlyCollection<string> GetScopes()
        => _machine.GetScopes();

    public event Action<ScopeLifecycleInfo>? ScopeStateChanged
    {
        add => _machine.ScopeStateChanged += value;
        remove => _machine.ScopeStateChanged -= value;
    }

    // ── 渲染段（StateMachine 委托的 Func） ──

    private async Task<ScopeLoadResult> RenderAsync(string scope, string configPath, bool forceReload, CancellationToken cancellationToken)
    {
        // L5/相位可观测：每个出口都产出 LoadOutcome（phase + reasonCode + 真实挂载数 + 逐段耗时），
        // 不再由本层自拼失败文案、也不再在失败时把结构事实清零（D3 / D8 / D21）。
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var elapsed = new Dictionary<string, long>(StringComparer.Ordinal);

        ScopeLoadResult Reject(LoadPhase phase, LoadReasonCode reason, string? detail,
            int mounted = 0, int hostChild = 0)
        {
            var outcome = new LoadOutcome
            {
                Phase = phase,
                Reason = reason,
                Detail = detail,
                MountedCount = mounted,
            }.WithElapsed("total", clock.ElapsedMilliseconds);
            foreach (var pair in elapsed)
                outcome = outcome.WithElapsed(pair.Key, pair.Value);

            var rejected = new ScopeLoadResult(scope, false, 0, hostChild, outcome.Describe(scope))
            {
                Outcome = outcome,
            };
            FrontEndDrivenLog.Log("ScopeLifecycleAdapter_render_rejected", new
            {
                scope,
                configPath,
                stage = outcome.Code,
                phase = phase.ToString().ToLowerInvariant(),
                reason = reason.ToString(),
                detail,
                mounted,
                hostChild,
                elapsed = LoadOutcomeText.DescribeElapsed(outcome),
            });
            return rejected;
        }

        // ① 宿主解析（唯一权威链路：HostMountService → ContainerRegistry）
        var handle = _hostMount.ResolveByScope(scope);
        if (handle == null)
            return Reject(LoadPhase.Resolve, LoadReasonCode.HostUnbound, null);

        var host = handle.Control;
        if (host == null)
            return Reject(LoadPhase.Resolve, LoadReasonCode.HostControlMissing,
                $"宿主控件 '{scope}' 未注册到 ControlPool");

        // ② 配置加载
        UIConfiguration? config;
        try
        {
            config = await _configLoader(configPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Reject(LoadPhase.Resolve, LoadReasonCode.ConfigLoaderCrashed,
                $"{ex.GetType().Name}: {ex.Message}");
        }

        if (config == null)
            return Reject(LoadPhase.Resolve, LoadReasonCode.ConfigLoadFailed, "配置加载结果为 null");

        // ②·F1 渲染宿主循环防护（RenderHostCycleGuard）：状态管线渲染段唯一权威闸门。
        // 命中"配置声明了它正在渲染进入的作用域/宿主控件"→ 拒绝渲染，Succeeded=false + 校验文案，
        // 由 ScopeLifecycleStateMachine 落 Failed 终态，走既有错误链路，绝不进入 ⑤ UI 渲染——
        // 从源头阻断"壳误载为内容"的循环宿主注入（不再触发 WinForms 循环控件引用异常）。
        var cycleGuard = RenderHostCycleGuard.Validate(config, scope, handle);
        if (!cycleGuard.Allowed)
            return Reject(LoadPhase.Resolve, LoadReasonCode.CycleGuardRejected,
                cycleGuard.Error ?? "循环宿主注入已拦截");

        // ③ 生命周期：OnBeforeLoad 钩子（声明于 config.Lifecycle，经统一函数通道执行；
        //    失败不阻断渲染——钩子是附加行为，渲染主流程不受其影响）
        if (_platform != null && config.Lifecycle?.OnBeforeLoad is { Count: > 0 })
        {
            await ExecuteHooksSafelyAsync(config.Lifecycle.OnBeforeLoad, scope).ConfigureAwait(false);
        }
        elapsed["resolve"] = clock.ElapsedMilliseconds;

        // ④ 事件：Loading
        var phaseId = Path.GetFileName(configPath) ?? scope;
        if (_platform != null)
        {
            await _platform.PublishAsync(PlatformEvent.Loading(phaseId, scope, configPath)).ConfigureAwait(false);
        }

        // ⑤ UI 线程渲染
        var renderStart = clock.ElapsedMilliseconds;
        RenderRunResult result;
        try
        {
            result = await _uiDispatcher.InvokeAsync(
                () => _gate.LoadConfigAndRenderAsync(config, scope, host)).ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            return Reject(LoadPhase.Render, LoadReasonCode.HostClosed,
                $"{ex.GetType().Name}: {ex.Message}");
        }
        elapsed["render"] = clock.ElapsedMilliseconds - renderStart;

        // ⑥ E9 单一判据：成败只认 RenderRunResult.Succeeded（已内含 root 入宿主 + 内容层物理挂载 + 空收集判定）。
        // rootAttached/contentMounted 仅作诊断投影，不再参与此处二次判定。
        var rootAttached = result.RootAttached;
        var contentMounted = result.MountedCount > 0;
        var succeeded = result.Succeeded;
        if (succeeded)
        {
            _containers.MarkMounted(scope, mounted: true);
        }

        // ⑦ 生命周期：OnAfterLoad 钩子（挂载成功后才执行；渲染失败时跳过——避免在失效 UI 上运行初始化污染状态）。
        //    向后兼容：未声明 lifecycle.onAfterLoad 时回退执行旧 initCommands（initCommands → lifecycle 迁移期双支持）。
        //    W2 有界：此前是无令牌无上界的裸 await ⇒ 钩子/初始化命令不返回时 scope 永久停在 Loading
        //    （实测：命令 30.2s 才被判 Hang，而 scope 永远不落 Failed）。现由 BoundedWait 按预算放弃/取消，
        //    并以 LoadResult(false) 让状态机走 Loading→Failed(timeout)，不新增定时器、不留中间态。
        var degraded = new List<string>();
        if (succeeded)
        {
            var afterLoadHooks = config.Lifecycle?.OnAfterLoad;
            var hasAfterLoadWork = afterLoadHooks is { Count: > 0 }
                || config.InitCommandSpecs is { Count: > 0 }
                || config.InitCommands is { Count: > 0 };
            if (hasAfterLoadWork)
            {
                // L3 取消贯通：afterLoad 预算从「只放弃等待」升级为「真取消」——预算耗尽即取消工作本身。
                // 相位内把加载会话收窄为带预算的令牌（共享阶段账本），initCommands/渲染函数读到的就是会到期的令牌；
                // 等待仍按 giveUp 判 Abandoned（保住「超时」归因），取消只作用于工作。
                // 取消比放弃早 CancelLead 落定：同刻触发会让「超时」与「取消」互相改写归因（UI-1 同族病灶）。
                using var afterLoadBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                afterLoadBudget.CancelAfter(_afterLoadBudget - LoadBudget.CancelLead);
                using var phaseSession = LoadSession.Begin(scope, configPath, afterLoadBudget.Token, UiTimeouts.AfterLoadCap);

                var postLoadStart = clock.ElapsedMilliseconds;
                Task<InitBatchResult> afterLoadWork = afterLoadHooks is { Count: > 0 }
                    ? ExecuteHooksSafelyAsync(afterLoadHooks, scope, afterLoadBudget.Token)
                    : ExecuteInitCommandsAsync(config, scope, afterLoadBudget.Token);
                var bound = WaitBound.Bounded("scope.afterLoad:" + scope, (int)_afterLoadBudget.TotalMilliseconds);
                var hook = await BoundedWait.AwaitAsync(CompletedTrue(afterLoadWork), bound, cancellationToken).ConfigureAwait(false);
                elapsed["postload"] = clock.ElapsedMilliseconds - postLoadStart;

                if (!hook.IsSuccess)
                {
                    // E01：挂载态必须先回滚再落 Failed——afterLoad 失败时控件树虽已挂，但本 scope 不是「可用已挂载」，
                    // 保留 MarkMounted(true) 会让容器状态与本次 LoadAsync 的结论相反（Failed + Mounted）。
                    // 注：回滚只改标记、不拆控件树（D10 的可见性反向属批 3，本批不扩大改动面）。
                    _containers.MarkMounted(scope, mounted: false);
                    var reason = hook.Outcome switch
                    {
                        TimeoutOutcome.Abandoned => LoadReasonCode.PostLoadTimedOut,
                        TimeoutOutcome.Cancelled => LoadReasonCode.PostLoadCanceled,
                        _ => LoadReasonCode.PostLoadFailed,
                    };
                    // D21：超时/失败行必须能回答「最后完成段是什么」——阶段轨迹来自 LoadSession（唯一会话对象）。
                                        var workStillRunning = !afterLoadWork.IsCompleted;
                    var detail = hook.Outcome == TimeoutOutcome.Abandoned
                        ? $"batchBudget={_afterLoadBudget.TotalMilliseconds:F0}ms; itemCap={UiTimeouts.AfterLoadCap.TotalMilliseconds:F0}ms; work-still-running={(workStillRunning ? "true" : "false")}; loadStages=[{LoadSession.DescribeStages()}]"
                        : $"{hook.Outcome}: {hook.Error?.Message}; loadStages=[{LoadSession.DescribeStages()}]";
                    return Reject(LoadPhase.PostLoad, reason, detail,
                        result.MountedCount, result.HostActualChildCount);
                }

                // U6 单判据：afterLoad 的实际结局并入 load 结论。
                // 「渲染成功」与「必需初始化不可用」不得同时为真（旧实现只 Log 后继续 SetSuccess）。
                // B3：必需/可选分开——可选条目失败只降级（进 LoadOutcome.Degraded），永否决不了加载。
                var afterLoadBatch = await afterLoadWork.ConfigureAwait(false);
                var afterLoadKind = afterLoadBatch.RequiredWorst;
                if (afterLoadKind != CallOutcomeKind.Completed)
                {
                    if (InitCommandFailureIsFatal)
                    {
                        _containers.MarkMounted(scope, mounted: false);
                        return Reject(LoadPhase.PostLoad, LoadReasonCode.PostLoadFailed,
                            $"{afterLoadKind}; policy=fatal; loadStages=[{LoadSession.DescribeStages()}]",
                            result.MountedCount, result.HostActualChildCount);
                    }

                    // warn 策略：不否决加载，但降级项是一等结果（L4），必须进 LoadOutcome 而不是只进日志。
                    degraded.Add($"postload:{afterLoadKind}");
                    FrontEndDrivenLog.Log("ScopeLifecycleAdapter_afterLoad_degraded",
                        new { scope, outcome = afterLoadKind.ToString(), policy = "warn" });
                }

                if (afterLoadBatch.HasOptionalFailure)
                {
                    // 可选失败独立记账：不走 InitCommandFailureIsFatal，但必须出现在 LoadOutcome.Degraded 里。
                    foreach (var failure in afterLoadBatch.OptionalFailures)
                        degraded.Add($"postload:optional:{failure}");

                    FrontEndDrivenLog.Log("ScopeLifecycleAdapter_afterLoad_optional_degraded",
                        new
                        {
                            scope,
                            optional = afterLoadBatch.OptionalFailures,
                            worst = afterLoadBatch.OptionalWorst.ToString(),
                            loadStages = LoadSession.DescribeStages(),
                        });
                }
            }
        }

        // ⑧ 事件：Loaded
        if (_platform != null)
        {
            await _platform.PublishAsync(PlatformEvent.Loaded(
                phaseId, scope, configPath, result.RenderExecuted ? result.MountedCount : 0)).ConfigureAwait(false);
        }

        // 诊断：单一判据的成功/失败落日志；rootAttached/contentMounted 仅解释失败原因。
        FrontEndDrivenLog.Log("ScopeLifecycleAdapter_render_outcome",
            new
            {
                scope,
                configPath,
                renderSucceeded = succeeded,
                rootAttached,
                hostActualChildCount = result.HostActualChildCount,
                contentMounted,
                mountVisible = succeeded
            });

        // E02：失败原因由结果契约给出（每个合取项一条），本层不再用三元表达式反推、也不把其余失败压成一句。
        var failureReason = succeeded ? null : result.FailureReason ?? "渲染未成功（结果契约未给出原因）";
        if (!succeeded)
        {
            return Reject(LoadPhase.Render, LoadReasonCode.RenderFailed, failureReason,
                result.MountedCount, result.HostActualChildCount);
        }

        var successOutcome = new LoadOutcome
        {
            Phase = LoadPhase.Completed,
            MountedCount = result.MountedCount,
            CollectedCount = result.CollectedCount,
            AppliedCount = result.AppliedCount,
        }.WithElapsed("total", clock.ElapsedMilliseconds);
        foreach (var pair in elapsed)
            successOutcome = successOutcome.WithElapsed(pair.Key, pair.Value);
        foreach (var item in degraded)
            successOutcome = successOutcome.WithDegraded(item);

        return new ScopeLoadResult(scope, true, 0, result.HostActualChildCount, null)
        {
            Outcome = successOutcome,
        };
    }

    // ── 生命周期钩子执行（安全包装：钩子失败记日志并归结局，不阻断后续清理）──

    /// <summary>
    /// initCommands 失败策略（U6 回退位）：fail（默认，失败即 load 失败）/ warn（仅可见化降级）。
    /// 回退：<c>FILEDRIVEN_INIT_COMMAND_POLICY=warn</c>。
    /// </summary>
    private static readonly bool InitCommandFailureIsFatal = ResolveInitCommandPolicy();

    private static bool ResolveInitCommandPolicy()
    {
        var raw = Environment.GetEnvironmentVariable("FILEDRIVEN_INIT_COMMAND_POLICY");
        return !string.Equals(raw, "warn", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<InitBatchResult> ExecuteHooksSafelyAsync(IEnumerable<string> hookNames, string scope,
        CancellationToken cancellationToken = default)
    {
        if (_platform == null)
            return InitBatchResult.Completed;

        try
        {
            // 钩子通道无逐条 optional 声明（声明面在 initCommands/lifecycle 列表），整体视为必需。
            var kind = await LifecycleHookExecutor.ExecuteHooksAsync(_platform, hookNames, scope, cancellationToken)
                .ConfigureAwait(false);
            return InitBatchResult.FromSingle(kind);
        }
        catch (OperationCanceledException)
        {
            FrontEndDrivenLog.Log("ScopeLifecycleAdapter_lifecycle_hook_cancelled",
                new { scope, loadStages = LoadSession.DescribeStages() });
            return InitBatchResult.FromSingle(CallOutcomeKind.Canceled);
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("ScopeLifecycleAdapter_lifecycle_hook_error",
                new { scope, error = ex.Message, exceptionType = ex.GetType().FullName });
            return InitBatchResult.FromSingle(CallOutcomeKind.Failed);
        }
    }

    /// <summary>
    /// initCommands 执行（initCommands → lifecycle.onAfterLoad 迁移期双支持）：
    /// 收敛为 <see cref="InitCommandExecutor"/> 的薄委托，与 lifecycle 钩子共用同一命令语义
    /// （裸函数名 / `exec &lt;Func&gt; [k=v...] output=&lt;Control&gt;`）。返回批量结论（必需 / 可选分离）。
    /// <para>取消（L3）：令牌进入执行器，条目间短路，不再「预算到了还在逐条发起」。</para>
    /// </summary>
    private async Task<InitBatchResult> ExecuteInitCommandsAsync(UIConfiguration config, string scope,
        CancellationToken cancellationToken = default)
        => config.InitCommandSpecs is { Count: > 0 }
            ? await InitCommandExecutor.ExecuteSpecsAsync(_platform, config.InitCommandSpecs, scope, cancellationToken)   // B3：requires 相位门 + 逐条 optional
                .ConfigureAwait(false)
            : InitBatchResult.FromSingle(
                await InitCommandExecutor.ExecuteAllAsync(_platform, config.InitCommands, scope, cancellationToken)        // 旧字符串通道（零回归）
                    .ConfigureAwait(false));

    /// <summary>把无返回值的工作任务适配成 <see cref="BoundedWait.AwaitAsync{T}"/> 可等待的完成信号（异常原样传递，由 BoundedWait 归为 Failed）。</summary>
    private static async Task<bool> CompletedTrue(Task work)
    {
        await work.ConfigureAwait(false);
        return true;
    }

}
