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
    /// ⑦ afterLoad（OnAfterLoad / initCommands）等待上界。
    /// <para>取值依据：与框架既有"命令停滞"判据同值（<see cref="TimingDefaults.HangStall"/> = 30s）——
    /// 实测卡死点正是 afterLoad 不回：命令在 30.2s 才被判 Hang，而 scope 此前会永久停在 Loading。
    /// 让 scope 在**同一阈值**落 Failed，两个判据对同一事实给出同一时刻的结论。</para>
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

        var budget = afterLoadBudget ?? UiTimeouts.AfterLoad;
        if (budget <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(afterLoadBudget), "afterLoad 上界必须为正（无上界会让 Loading 永久停住）");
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
        // ① 宿主解析（唯一权威链路：HostMountService → ContainerRegistry）
        var handle = _hostMount.ResolveByScope(scope);
        if (handle == null)
            return Reject(scope, configPath, "host-binding", $"scope '{scope}' 未绑定宿主，无法渲染");

        var host = handle.Control;
        if (host == null)
            return Reject(scope, configPath, "host-control", $"宿主 '{scope}' 的控件未注册到 ControlPool，无法渲染");

        // ② 配置加载
        var config = await _configLoader(configPath).ConfigureAwait(false);
        if (config == null)
            return Reject(scope, configPath, "config-load", "配置加载失败");

        // ②·F1 渲染宿主循环防护（RenderHostCycleGuard）：状态管线渲染段唯一权威闸门。
        // 命中"配置声明了它正在渲染进入的作用域/宿主控件"→ 拒绝渲染，Succeeded=false + 校验文案，
        // 由 ScopeLifecycleStateMachine 落 Failed 终态，走既有错误链路，绝不进入 ⑤ UI 渲染——
        // 从源头阻断"壳误载为内容"的循环宿主注入（不再触发 WinForms 循环控件引用异常）。
        var cycleGuard = RenderHostCycleGuard.Validate(config, scope, handle);
        if (!cycleGuard.Allowed)
            return Reject(scope, configPath, "cycle-guard", cycleGuard.Error ?? "循环宿主注入已拦截");

        // ③ 生命周期：OnBeforeLoad 钩子（声明于 config.Lifecycle，经统一函数通道执行；
        //    失败不阻断渲染——钩子是附加行为，渲染主流程不受其影响）
        if (_platform != null && config.Lifecycle?.OnBeforeLoad is { Count: > 0 })
        {
            await ExecuteHooksSafelyAsync(config.Lifecycle.OnBeforeLoad, scope).ConfigureAwait(false);
        }

        // ④ 事件：Loading
        var phaseId = Path.GetFileName(configPath) ?? scope;
        if (_platform != null)
        {
            await _platform.PublishAsync(PlatformEvent.Loading(phaseId, scope, configPath)).ConfigureAwait(false);
        }

        // ⑤ UI 线程渲染（EcsGate 原子操作：内部先销毁旧 scope → composition.Execute → ExecuteRenderStage(scope)）
        // E-02：宿主关闭时 InvokeAsync 以 ObjectDisposedException 明确失败，此处显式分支落 Failed，
        // 不再解引用 default! 产生 NRE（也不会被上层误判成功）。
        RenderRunResult result;
        try
        {
            result = await _uiDispatcher.InvokeAsync(
                () => _gate.LoadConfigAndRenderAsync(config, scope, host)).ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            FrontEndDrivenLog.Log("ScopeLifecycleAdapter_render_host_closed",
                new { scope, configPath, error = ex.Message });
            return new ScopeLoadResult(scope, false, 0, 0, $"宿主窗口已关闭，无法在 UI 线程渲染：{ex.Message}");
        }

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
        if (succeeded)
        {
            var afterLoadHooks = config.Lifecycle?.OnAfterLoad;
            Task<CallOutcomeKind>? afterLoadWork = afterLoadHooks is { Count: > 0 }
                ? ExecuteHooksSafelyAsync(afterLoadHooks, scope)
                : (config.InitCommandSpecs is { Count: > 0 } || config.InitCommands is { Count: > 0 })
                    ? ExecuteInitCommandsAsync(config, scope)
                    : null;
            if (afterLoadWork is not null)
            {
                var bound = WaitBound.Bounded("scope.afterLoad:" + scope, (int)_afterLoadBudget.TotalMilliseconds);
                var hook = await BoundedWait.AwaitAsync(CompletedTrue(afterLoadWork), bound, cancellationToken).ConfigureAwait(false);
                if (!hook.IsSuccess)
                {
                    // E01：挂载态必须先回滚再落 Failed——afterLoad 失败时控件树虽已挂，但本 scope 不是「可用已挂载」，
                    // 保留 MarkMounted(true) 会让容器状态与本次 LoadAsync 的结论相反（Failed + Mounted）。
                    _containers.MarkMounted(scope, mounted: false);
                    return Reject(scope, configPath,
                        hook.Outcome == TimeoutOutcome.Abandoned ? "afterLoad-timeout" : "afterLoad-" + hook.Outcome,
                        hook.Outcome == TimeoutOutcome.Abandoned
                            ? $"afterLoad 超过 {_afterLoadBudget.TotalMilliseconds:F0}ms 未返回（钩子仍在执行；scope 落 Failed，不再停在 Loading）"
                            : $"afterLoad {hook.Outcome}: {hook.Error?.Message}");
                }

                // U6 单判据：afterLoad 的实际结局并入 load 结论。
                // 「渲染成功」与「交互初始化不可用」不得同时为真（旧实现只 Log 后继续 SetSuccess）。
                var afterLoadKind = await afterLoadWork.ConfigureAwait(false);
                if (afterLoadKind != CallOutcomeKind.Completed)
                {
                    if (InitCommandFailureIsFatal)
                    {
                        _containers.MarkMounted(scope, mounted: false);
                        return Reject(scope, configPath, "afterLoad-" + afterLoadKind,
                            $"afterLoad 未全部成功（{afterLoadKind}）：initCommands/onAfterLoad 失败即 load 失败；" +
                            "回退开关 FILEDRIVEN_INIT_COMMAND_POLICY=warn");
                    }

                    FrontEndDrivenLog.Log("ScopeLifecycleAdapter_afterLoad_degraded",
                        new { scope, outcome = afterLoadKind.ToString(), policy = "warn" });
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
        return new ScopeLoadResult(
            scope,
            succeeded,
            0,
            result.HostActualChildCount,
            succeeded ? null : result.FailureReason ?? "渲染未成功（结果契约未给出原因）");
    }

    /// <summary>渲染段拒绝出口（单一实现）：失败原因必须可见——早退分支此前无任何日志，
    /// 使「首屏空白」只能靠读代码推演。统一落到 ScopeLifecycleAdapter_render_rejected。
    /// </summary>
    private static ScopeLoadResult Reject(string scope, string configPath, string stage, string error)
    {
        FrontEndDrivenLog.Log("ScopeLifecycleAdapter_render_rejected",
            new { scope, configPath, stage, error });
        return new ScopeLoadResult(scope, false, 0, 0, error);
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

    private async Task<CallOutcomeKind> ExecuteHooksSafelyAsync(IEnumerable<string> hookNames, string scope)
    {
        if (_platform == null)
            return CallOutcomeKind.Completed;

        try
        {
            return await LifecycleHookExecutor.ExecuteHooksAsync(_platform, hookNames, scope).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("ScopeLifecycleAdapter_lifecycle_hook_error",
                new { scope, error = ex.Message, exceptionType = ex.GetType().FullName });
            return CallOutcomeKind.Failed;
        }
    }

    /// <summary>
    /// initCommands 执行（initCommands → lifecycle.onAfterLoad 迁移期双支持）：
    /// 收敛为 <see cref="InitCommandExecutor"/> 的薄委托，与 lifecycle 钩子共用同一命令语义
    /// （裸函数名 / `exec &lt;Func&gt; [k=v...] output=&lt;Control&gt;`）。返回批量最差结局。
    /// </summary>
    private Task<CallOutcomeKind> ExecuteInitCommandsAsync(UIConfiguration config, string scope)
        => config.InitCommandSpecs is { Count: > 0 }
            ? InitCommandExecutor.ExecuteSpecsAsync(_platform, config.InitCommandSpecs, scope)   // B3：带 requires 相位门 + pending 重放
            : InitCommandExecutor.ExecuteAllAsync(_platform, config.InitCommands, scope);        // 旧字符串通道（零回归）

    /// <summary>把无返回值的工作任务适配成 <see cref="BoundedWait.AwaitAsync{T}"/> 可等待的完成信号（异常原样传递，由 BoundedWait 归为 Failed）。</summary>
    private static async Task<bool> CompletedTrue(Task work)
    {
        await work.ConfigureAwait(false);
        return true;
    }

}
