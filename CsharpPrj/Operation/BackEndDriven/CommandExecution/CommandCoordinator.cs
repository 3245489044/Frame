using System;
using System.Diagnostics;
using System.Linq;
using ECS.Core;
using ExecutionFramework.Engine.Core;
using Modules.Threading;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.Execution;
using BackEndDriven.Diagnostics;
using BackEndDriven.CommandExecution.Context;
using Modules.Parsing.Parsing;
using Modules.Parsing.Invocation;
using CommandFramework.Utilities;
using CommandFramework.Execution;
using TConfig;

namespace BackEndDriven.CommandExecution;


public class CommandSystemCoordinator
{
    private readonly EntityManager _entityManager;
    private readonly Dictionary<string, ICommandSystem> _systems = new(StringComparer.OrdinalIgnoreCase);
    private ParseCommandSystem? _parseSystem;
    private ICommandTelemetry? _telemetry;   // 运行期实时错误/慢-卡死报告（S1；可空=关闭，缺省静默）

    // —— 共享慢/卡死监视器（批级共享，替代逐命令 CTS/双定时器/Task.Run；空闲自停）——
    private static readonly TimeSpan WatchPoll = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 失败是否立即停脚本（fail-fast，默认 true）：命令失败 → 终止作用域 + 后续命令恰在命令边界被短路。
    /// 环境变量 FILEDRIVEN_HALT_ON_FAILURE=off/false/0 可回滚为「仅标记失败、继续后续命令」。
    /// </summary>
    private static readonly bool HaltOnFailure = ResolveHaltOnFailure();

    private static bool ResolveHaltOnFailure()
    {
        var raw = Environment.GetEnvironmentVariable("FILEDRIVEN_HALT_ON_FAILURE");
        if (string.IsNullOrWhiteSpace(raw)) return true;
        return !(string.Equals(raw, "off", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)
                 || raw == "0");
    }
    private readonly object _watchSync = new();
    private readonly List<ActiveCommand> _activeCommands = new();
    private Task? _watchLoop;
    private bool _watchRunning;

    /// <summary>
    /// 未声明 timeout 的异步命令默认执行上界（毫秒；0 = 不设上界，可回退旧语义）。
    /// 为什么要非 0 缺省：无上界的 await 一旦永不返回，命令/脚本只能靠关窗兜底（判 Inconclusive：
    /// 既不失败也不完成，无预算账、无归因）；声明了 timeout 的命令优先用声明值，不受此缺省影响。
    /// 回退：<c>FILEDRIVEN_COMMAND_TIMEOUT_MS=0</c> 显式恢复「不限」。
    /// </summary>
    private static readonly long DefaultAsyncCommandBudgetFallbackMs =
        (long)UiTimeouts.AsyncCommandDefault.TotalMilliseconds;

    private static readonly long DefaultAsyncCommandBudgetMs = ResolveDefaultAsyncCommandBudgetMs();

    private static long ResolveDefaultAsyncCommandBudgetMs()
    {
        var raw = Environment.GetEnvironmentVariable("FILEDRIVEN_COMMAND_TIMEOUT_MS");
        if (string.IsNullOrWhiteSpace(raw)) return DefaultAsyncCommandBudgetFallbackMs;
        if (!long.TryParse(raw, out var ms)) return DefaultAsyncCommandBudgetFallbackMs;
        return ms > 0 ? ms : 0;
    }

    public CommandSystemCoordinator(EntityManager entityManager)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        RegisterDefaultSystems();
    }

    public ParseCommandSystem ParseSystem => _parseSystem!;

    private void RegisterDefaultSystems()
    {
        _parseSystem = new ParseCommandSystem(_entityManager);
        RegisterSystem(_parseSystem);
        RegisterSystem(new EchoSystem(_entityManager));
        RegisterSystem(new SleepSystem(_entityManager));
        RegisterSystem(new CloseSystem(_entityManager));
        RegisterSystem(new SideloadSystem(_entityManager));
        RegisterSystem(new ListSystem(_entityManager));
        RegisterSystem(new LoadSystem(_entityManager));
        RegisterSystem(new ExecSystem(_entityManager));
        RegisterSystem(new WaitUntilSystem(_entityManager));
        RegisterSystem(new ExitSystem(_entityManager));
        RegisterSystem(new ShowSystem(_entityManager));
        RegisterSystem(new LookSystem(_entityManager));
        RegisterSystem(new DiscoverSystem(_entityManager));
        RegisterSystem(new AssertSystem(_entityManager));
        RegisterSystem(new ValidateSystem(_entityManager));
        RegisterSystem(new ValidateMountSystem(_entityManager));
        RegisterSystem(new ClickSystem(_entityManager));
        RegisterSystem(new SetSystem(_entityManager));
        RegisterSystem(new GetSystem(_entityManager));
        RegisterSystem(new PointerMoveSystem(_entityManager));
        RegisterSystem(new AwaitValueSystem(_entityManager));
    }

    public void RegisterSystem(ICommandSystem system)
    {
        foreach (var action in system.HandledActions)
        {
            _systems[action] = system;
        }
    }

    /// <summary>
    /// 已注册动作集（运行期真实注册表 = 单一权威）：加载期校验器经此投影，
    /// 禁再维护第二张手写动作白名单（新增 action = 只改 RegisterSystem 一行）。
    /// </summary>
    public IReadOnlyCollection<string> RegisteredActions => _systems.Keys.ToArray();

    /// <summary>挂接运行期实时错误/慢-卡死遥测（null 关闭；由装配方按驱动需要启用）。</summary>
    public void AttachTelemetry(ICommandTelemetry? telemetry)
        => _telemetry = telemetry;

    /// <summary>
    /// 命令开始回调（宿主取证接线：进程被不可捕获终止时，下次启动据此回答「在途是哪一条命令」）。
    /// 参数 = 命令序号 / action / target；未接线 = 不做任何事（零开销）。
    /// </summary>
    public Action<int, string?, string?>? CommandStarted { get; set; }

    /// <summary>
    /// IEF+ C1：结果集增量单写——命令协调器为**唯一写者**：每完成一条命令即追加一条结果，使
    /// 「任何时刻 CommandResults.Count == 已执行数」（关窗时可读回真实已执行数，禁 totalCommands=0 丢尾）。
    /// 由执行入口（FileDrivenPipelineRunner）挂接为运行期上下文的 CommandResults 列表；未挂接 = 旧批量语义不变。
    /// </summary>
    public List<CommandLineResult>? ResultSink { get; set; }

    /// <summary>把已结算命令实体追加进结果集（未挂接 sink / 状态仍 Executing ⇒ 跳过；不重复记录）。</summary>
    private void RecordSink(Entity entity, CommandMetaComponent meta)
    {
        var sink = ResultSink;
        if (sink is null) return;
        if (!_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var status)) return;
        if (status.State == CommandState.Executing) return; // 尚未结算（由后续 MarkFailed 分支补记）

        var success = status.State == CommandState.Success;
        var errorMessage = status.ErrorMessage ?? (success ? null : $"Command failed: {status.State}");
        sink.Add(new CommandLineResult
        {
            LineNumber = meta.Index,
            CommandText = meta.RawCommand,
            Success = success,
            Message = errorMessage ?? (meta.Target ?? meta.Action),
            Duration = TimeSpan.FromMilliseconds(status.DurationMs)
        });
    }

    /// <summary>慢/卡死报告是否已启用（遥测存在且任一阈值 &gt; 0）。</summary>
    private static bool TelemetryMonitorEnabled(ICommandTelemetry? telemetry)
        => telemetry is not null
           && (telemetry.Options.SlowReport > TimeSpan.Zero || telemetry.Options.HangReport > TimeSpan.Zero);

    /// <summary>命令开始执行时登记进共享监视器（仅在监视启用时；无遥测/阈值清零 = 零登记开销）。</summary>
    private void RegisterActive(ActiveCommand cmd)
    {
        lock (_watchSync) _activeCommands.Add(cmd);
        EnsureWatchRunning();
    }

    /// <summary>命令结束（成功/失败/异常）时移出共享监视器。真卡死（永不返回）不会到达此处 → 停留供监视器判卡。</summary>
    private void UnregisterActive(ActiveCommand cmd)
    {
        lock (_watchSync) _activeCommands.Remove(cmd);
    }

    /// <summary>惰性启动共享监视器：单条后台轮询任务、批级启动、空闲自停，替代逐命令 CTS+双定时器+Task.Run。</summary>
    private void EnsureWatchRunning()
    {
        lock (_watchSync)
        {
            if (_watchRunning) return;
            if (!TelemetryMonitorEnabled(_telemetry)) return;
            _watchRunning = true;
            _watchLoop = Task.Run(WatchLoopAsync);
        }
    }

    // 声明式等待豁免：sleep/wait 的 target = 脚本声明的等待毫秒数；exec 的命令级 timeout = 脚本声明的等待上界
    // （如 Cline_PoolReady 等待外部服务就绪）。扣除「声明时长 + 余量」后仍超阈才报慢/卡死——
    // 真卡死（远超声明仍未返回）依旧被捕获。
    private static readonly HashSet<string> DeclaredWaitActions = new(StringComparer.OrdinalIgnoreCase) { "sleep", "wait" };
    private const long DeclaredWaitMarginMs = 5_000;

    private static long DeclaredWaitGraceMs(CommandMetaComponent meta)
    {
        if (meta.Action is not null && DeclaredWaitActions.Contains(meta.Action)
            && long.TryParse(meta.Target, out var ms) && ms > 0)
        {
            return ms + DeclaredWaitMarginMs;
        }

        // exec 命令级预算（timeout 元数据）= 脚本声明的等待上界：预算内不报慢/卡死（等待外部就绪语义规范化），
        // 超出预算仍未返回仍报卡死（真卡死不遗漏）。
        if (meta.Parameters is { } parameters
            && parameters.TryGetValue("timeout", out var raw)
            && long.TryParse(raw?.ToString(), out var budgetMs) && budgetMs > 0)
        {
            return budgetMs + DeclaredWaitMarginMs;
        }

        return 0;
    }

    /// <summary>共享监视器主循环：周期扫描仍在执行的命令，越过 SlowReport/HangReport 即即时上报；
    /// 无声明等待上界（GraceMs=0）的真卡死随后升级为<b>引擎内强制终止</b>（不外包给宿主关窗）。</summary>
    private async Task WatchLoopAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(WatchPoll).ConfigureAwait(false);

                ActiveCommand[] snapshot;
                lock (_watchSync)
                {
                    if (_activeCommands.Count == 0) return; // 批空闲 → 监视器自停（下次命令惰性重启）
                    snapshot = _activeCommands.ToArray();
                }

                var telemetry = _telemetry;
                if (!TelemetryMonitorEnabled(telemetry)) return; // 遥测被拆除 → 收尾（命令仍跑，交由下次惰性重启）
                var opts = telemetry.Options;

                foreach (var cmd in snapshot)
                {
                    bool stillActive;
                    lock (_watchSync) stillActive = _activeCommands.Contains(cmd);
                    if (!stillActive) continue; // 快命令已结束，跳过

                    var elapsedMs = cmd.Watch.ElapsedMilliseconds;
                    // 声明内等待不计入慢/卡判定（sleep/wait 的 target 即声明时长）：扣除豁免后仍超阈才报，
                    // 既消「脚本显式长等待被误报卡死」，又保住「远超声明仍未返回=真卡死」的捕获能力。
                    var chargeableMs = elapsedMs - cmd.GraceMs;
                    if (chargeableMs <= 0) continue;

                    if (!cmd.SlowReported && opts.SlowReport > TimeSpan.Zero && chargeableMs >= opts.SlowReport.TotalMilliseconds)
                    {
                        cmd.SlowReported = true;
                        telemetry.OnCommandSlowOrHang(cmd.Meta.Index, cmd.Meta.RawCommand, cmd.Meta.Action, cmd.Meta.Target, elapsedMs, isHang: false);
                    }

                    if (!cmd.HangReported && opts.HangReport > TimeSpan.Zero && chargeableMs >= opts.HangReport.TotalMilliseconds)
                    {
                        cmd.HangReported = true;
                        telemetry.OnCommandSlowOrHang(cmd.Meta.Index, cmd.Meta.RawCommand, cmd.Meta.Action, cmd.Meta.Target, elapsedMs, isHang: true);

                        // 判卡 → 终止（AX.TerminationBipartition）：卡死是可判定事实，属 Budgetary，
                        // 必须引擎内强制；声明了等待上界的命令（GraceMs>0：sleep/wait/带 timeout 的 exec）有自身预算，不在此终结。
                        if (cmd.GraceMs <= 0 && cmd.Scope is { } scope && !scope.IsTerminated)
                        {
                            cmd.HangTerminated = true;
                            scope.Terminate(TerminationReason.Failed,
                                $"command-hang: 命令 #{cmd.Meta.Index}（{cmd.Meta.Action} {cmd.Meta.Target}）停滞 {elapsedMs}ms 未返回，引擎强制终止（不等待宿主关窗）");
                        }
                    }
                }
            }
        }
        finally
        {
            // 任一退出路径（空闲/遥测拆除/异常）都复位运行标志，供下次命令惰性重启
            lock (_watchSync) _watchRunning = false;
        }
    }

    /// <summary>一条正在执行命令的监视登记（共享监视器的最小观测单元）。</summary>
    private sealed class ActiveCommand
    {
        public ActiveCommand(CommandMetaComponent meta, Stopwatch watch, long graceMs, TerminationScope? scope)
        {
            Meta = meta;
            Watch = watch;
            GraceMs = graceMs;
            Scope = scope;
        }

        public CommandMetaComponent Meta { get; }
        public Stopwatch Watch { get; }

        /// <summary>声明内等待豁免毫秒（sleep/wait 的 target 声明时长 + 余量）；其它命令为 0。</summary>
        public long GraceMs { get; }

        /// <summary>命令所属终止作用域（判卡时据此在引擎内强制终止；null=无作用域，只能报告）。</summary>
        public TerminationScope? Scope { get; }

        public bool SlowReported;
        public bool HangReported;

        /// <summary>本命令已因卡死被监视器强制终止（供外层取消分支给出正确归因）。</summary>
        public volatile bool HangTerminated;
    }

    /// <summary>
    /// 同步批量执行，返回本批次<b>被跳过</b>的命令数（halt/exit/close 等 StopRequested 短路后仍为 Pending 的命令）。
    /// </summary>
    public int Update()
    {
        // 聚拢点重构：手写 for 循环收敛为 StaticPipeline<CommandContext>
        // （命令执行内核唯一入口，CommandPipelineFactory 承载编排与中止语义）。
        // 每条 pending 命令一个独立 Step，halt/取消经 Step.CanExecute 在命令边界短路。
        var pendingEntities = _entityManager.GetPendingCommandEntities();

        var context = new CommandPipelineContext
        {
            Entities = pendingEntities,
            StopRequested = false,
            Termination = TerminationScope.Current
        };

        var pipeline = CommandPipelineFactory.Create(
            pendingEntities,
            (entity, ctx) => ProcessEntity(entity, ctx));
        pipeline.Execute(context);

        // SkipCount 唯一自增点：短路命令不再执行、不产生结果行，只能在本批次边界结账。
        return context.SkipCount = CountSkipped(pendingEntities);
    }

    /// <summary>
    /// 异步更新：逐条处理 pending 命令，对实现 <see cref="IAsyncCommandSystem"/> 的命令以 await 执行
    /// （不阻塞命令线程），其余命令走同步 <see cref="ICommandSystem.Execute"/>。
    /// 返回本批次<b>被跳过</b>的命令数（halt / 空闲终止短路后仍为 Pending 的命令）。
    /// </summary>
    public async Task<int> UpdateAsync()
    {
        var pendingEntities = _entityManager.GetPendingCommandEntities();

        var context = new CommandPipelineContext
        {
            Entities = pendingEntities,
            StopRequested = false,
            Termination = TerminationScope.Current
        };

        foreach (var entity in pendingEntities)
        {
            if (TryIdleTerminate(context, entity)) break;
            if (context.StopRequested || context.Termination?.IsTerminated == true) break; // halt / 强制退出在命令边界短路
            await ProcessEntityAsync(entity, context).ConfigureAwait(false);
        }

        // SkipCount 唯一自增点：短路命令不再执行、不产生结果行，只能在本批次边界结账。
        return context.SkipCount = CountSkipped(pendingEntities);
    }

    /// <summary>最近一批「短路跳过」命令的声明序号（0 基 meta.Index），供结果账落跳过明细。</summary>
    public IReadOnlyList<int> LastSkippedIndexes => _lastSkippedIndexes;

    private readonly List<int> _lastSkippedIndexes = new();

    /// <summary>
    /// 统计本批次中「已入队但从未执行」的命令：终态为 Pending（未进入 Executing，也未落 Success/Failed/ParseError）。
    /// </summary>
    private int CountSkipped(List<Entity> pendingEntities)
    {
        var skipped = 0;
        _lastSkippedIndexes.Clear();
        foreach (var entity in pendingEntities)
        {
            if (_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var status)
                && status.State == CommandState.Pending)
            {
                skipped++;
                // 跳过必须留痕：只给一个 skipped 数字时，「哪些命令从未执行」不可判。
                if (_entityManager.TryGetComponent<CommandMetaComponent>(entity, out var meta))
                {
                    _lastSkippedIndexes.Add(meta.Index);
                }
            }
        }

        return skipped;
    }

    /// <summary>
    /// 命令空闲窗口执法（Budget.Idle 的唯一消费者）：命令边界发现「无真实推进超过 idle」→
    /// 终止作用域并以结构化失败收口（不再依赖用户关窗）。
    /// </summary>
    private bool TryIdleTerminate(CommandPipelineContext context, Entity entity)
    {
        var scope = context.Termination ?? TerminationScope.Current;
        if (scope is not { IsIdleExpired: true }) return false;

        scope.Terminate(TerminationReason.IdleHung, $"命令空闲超过 {scope.IdleWindow}");
        context.StopRequested = true;
        _entityManager.SetComponent(entity, new CommandStatusComponent
        {
            State = CommandState.Failed,
            ErrorMessage = $"命令空闲超过 {scope.IdleWindow}，强制退出（后续命令不再执行）",
            // 空闲超时属于「执行没跑成」，不是用例断言不达标。
            FailureClass = CommandFailureClass.Timeout
        });
        return true;
    }

    /// <summary>异步单命令更新（对应同步 <see cref="Update(Entity)"/>，供异步调用方使用）。</summary>
    public async Task UpdateAsync(Entity entity)
    {
        if (!_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var status))
            return;

        if (status.State != CommandState.Pending)
            return;

        await ProcessEntityAsync(entity).ConfigureAwait(false);
    }

    public void Update(Entity entity)
    {
        if (!_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var status))
            return;

        if (status.State != CommandState.Pending)
            return;

        // 单命令路径无后续命令可短路，无需承载 halt 语义的上下文（ProcessEntity 的 ctx 在此为写后即弃，
        // 收敛为 null 消除无效 StopRequested 写入——R:2.1）。
        ProcessEntity(entity);
    }

    private void ProcessEntity(Entity entity, CommandPipelineContext? ctx = null)
    {
        if (!_entityManager.TryGetComponent<CommandMetaComponent>(entity, out var meta))
            return;

        if (TryIdleTerminateBeforeRun(entity, ctx)) return;

        _entityManager.SetComponent(entity, new CommandStatusComponent
        {
            State = CommandState.Executing,
            DurationMs = 0
        });

        // 运行期实时：命令开始
        _telemetry?.OnCommandBegin(meta.Index, meta.RawCommand, meta.Action, meta.Target);
        CommandStarted?.Invoke(meta.Index, meta.Action, meta.Target);

        var sw = Stopwatch.StartNew();
        bool hasSystem = _systems.TryGetValue(meta.Action, out var system);

        // 运行期慢/卡死报告：命令登记进共享监视器（批级共享轮询，空闲自停），替代逐命令 CTS/双定时器/Task.Run。
        // 快命令零监视资源；真卡死（同步体阻塞不返回）停留登记 → 由监视器并发判卡即时上报。
        var active = TelemetryMonitorEnabled(_telemetry)
            ? new ActiveCommand(meta, sw, DeclaredWaitGraceMs(meta), ctx?.Termination ?? TerminationScope.Current)
            : null;
        if (active is not null) RegisterActive(active);

        try
        {
            if (hasSystem)
            {
                system.Execute(entity, meta);
            }
            else
            {
                MarkFailed(entity, $"Unknown command: {meta.Action}", sw);
                return;
            }
        }
        catch (Exception ex)
        {
            LogCommandException(meta, ex);
            MarkFailed(entity, $"Command '{meta.Action}' error: {ex.Message}", sw, ex);
            return;
        }
        finally
        {
            if (active is not null) UnregisterActive(active);
            RecordSink(entity, meta); // IEF+ C1：命令完成即增量记录（单写者 = 协调器；任何时刻 Count == 已执行数）
        }

        if (_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var status)
            && status.State == CommandState.Executing)
        {
            MarkFailed(entity, $"Command '{meta.Action}' 执行后未设置最终状态", sw);
            RecordSink(entity, meta); // 结算后再记（finally 中因仍 Executing 被跳过）
            return;
        }

        // 失败熔断（统一口径）：命令自行标记 Failed（assert/exec 断言等）同样必须停脚本，
        // 不能因绕过 MarkFailed 而让前置门失效。受 FILEDRIVEN_HALT_ON_FAILURE 控制。
        ApplyFailureHalt(entity, meta, ctx);

        // halt 语义：exit/close 请求 → 停止后续命令（原 StopRequested 死代码修复）
        if (ctx != null
            && (_entityManager.HasComponent<ExitRequestComponent>(entity)
                || _entityManager.HasComponent<CloseRequestComponent>(entity)))
        {
            ctx.StopRequested = true;
        }

        // 成功路径无需再 Stop：MarkFailed 已 Stop 并记录时长；此处 Stop 为无效操作（sw 仅被 MarkFailed 消费）。
    }

    /// <summary>
    /// 在命令边界内执行异步命令系统：令牌与预算写入 <see cref="ExecutionBoundary"/>，
    /// 供函数注册表下游（UI 端口 / 持久化 / 业务等待）读取同一枚令牌，避免逐层拼装。
    /// </summary>
    private static async Task RunWithinBoundaryAsync(
        IAsyncCommandSystem system,
        Entity entity,
        CommandMetaComponent meta,
        CancellationToken token,
        long budgetMs)
    {
        using var boundary = ExecutionBoundary.Enter(token, budgetMs);
        await system.ExecuteAsync(entity, meta, token).ConfigureAwait(false);
    }

    /// <summary>异步命令处理：实现 <see cref="IAsyncCommandSystem"/> 的命令以 await 执行，其余走同步。</summary>
    private async Task ProcessEntityAsync(Entity entity, CommandPipelineContext? ctx = null)
    {
        if (!_entityManager.TryGetComponent<CommandMetaComponent>(entity, out var meta))
            return;

        if (TryIdleTerminateBeforeRun(entity, ctx)) return;

        _entityManager.SetComponent(entity, new CommandStatusComponent
        {
            State = CommandState.Executing,
            DurationMs = 0
        });

        // 运行期实时：命令开始
        _telemetry?.OnCommandBegin(meta.Index, meta.RawCommand, meta.Action, meta.Target);
        CommandStarted?.Invoke(meta.Index, meta.Action, meta.Target);

        var sw = Stopwatch.StartNew();
        bool hasSystem = _systems.TryGetValue(meta.Action, out var system);

        // 运行期慢/卡死报告：命令登记进共享监视器（批级共享轮询，空闲自停），替代逐命令 CTS/双定时器。
        // 快命令零监视资源；真卡死（await 永不返回）停留登记 → 由监视器并发判卡即时上报。
        var active = TelemetryMonitorEnabled(_telemetry)
            ? new ActiveCommand(meta, sw, DeclaredWaitGraceMs(meta), ctx?.Termination ?? TerminationScope.Current)
            : null;
        if (active is not null) RegisterActive(active);

        try
        {
            if (hasSystem)
            {
                if (system is IAsyncCommandSystem asyncSystem)
                {
                    // 命令级硬 deadline（脚本显式 timeout 才启用）：预算内正常等待，超时即强制退出该命令
                    // （不等待被取消方返回），由失败熔断停脚本；无 timeout 时保持原 await 语义（零回归）。
                    // 策略下沉 Modules（ExecutionBudgetPolicy）：解析/竞速/三态分类/迟到结果隔离单源；
                    // 取消令牌经 IAsyncCommandSystem 三参重载真正传入命令体（修复原 `_ =>` 丢弃）。
                    var budgetMs = ExecutionBudgetPolicy.TryReadBudgetMs(meta.Parameters);
                    // 未声明 timeout ⇒ 用默认上界（0 = 不设上界，保持旧语义）。
                    // 为什么需要：无上界的 await 一旦永不返回，只能靠关窗兜底，声明/执行差集无从结算。
                    if (budgetMs is null && DefaultAsyncCommandBudgetMs > 0) budgetMs = DefaultAsyncCommandBudgetMs;
                    if (budgetMs is { } declaredMs)
                    {
                        var outer = (ctx?.Termination ?? TerminationScope.Current)?.Token ?? CancellationToken.None;
                        // 令牌与截止时刻在命令边界内单源：下游端口/持久化/业务等待只读 ExecutionBoundary，
                        // 不再各自声明 CancellationToken.None（2026-11-30 #79 取消卡死的根因）。
                        var run = await ExecutionBudgetPolicy.RunAsync(
                            ct => RunWithinBoundaryAsync(asyncSystem, entity, meta, ct, declaredMs),
                            declaredMs,
                            outer).ConfigureAwait(false);

                        if (run.Outcome == ExecutionBudgetOutcome.TimedOut)
                        {
                            // 内层调用可能已先落失败终态并输出具体超时原因；协调器不得再覆盖成第二条“exec 超时”。
                            if (_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var settledTimeout)
                                && settledTimeout.State != CommandState.Executing)
                                return;
                            MarkFailed(entity, $"Command '{meta.Action}' 超时（{declaredMs}ms，强制退出）", sw);
                            return;
                        }

                        // 外层取消（窗体关闭/宿主终止）：命令已被放弃，必须落终态，否则只能报「未设置最终状态」。
                        if (run.Outcome == ExecutionBudgetOutcome.OuterCanceled)
                        {
                            // 命令体可能**先自行落了终态**：如 wait-until 本地预算到点，会先 SetFailure 再
                            // scope.Terminate；而该作用域令牌正是协调器这里当作 outer 的那一枚，竞速随后
                            // 看到 OuterCanceled 就把「超时」覆盖成了「被外层取消」。已有终态时保留命令自己的归因。
                            if (_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var settled)
                                && settled.State != CommandState.Executing)
                                return;

                            var hangNote = active is { HangTerminated: true }
                                ? "（command-hang：监视器判卡后引擎强制终止，不等待宿主关窗）"
                                : string.Empty;
                            MarkFailed(entity, $"Command '{meta.Action}' 被外层取消（窗体关闭/宿主终止，强制退出）{hangNote}", sw);
                            return;
                        }
                    }
                    else
                    {
                        // 未设上界（显式回退）：仍进入边界，保证下游端口拿到同一枚宿主终止令牌。
                        using var boundary = ExecutionBoundary.Enter(
                            (ctx?.Termination ?? TerminationScope.Current)?.Token ?? CancellationToken.None,
                            0);
                        await asyncSystem.ExecuteAsync(entity, meta).ConfigureAwait(false);
                    }
                }
                else
                {
                    system.Execute(entity, meta);
                }
            }
            else
            {
                MarkFailed(entity, $"Unknown command: {meta.Action}", sw);
                return;
            }
        }
        catch (Exception ex)
        {
            LogCommandException(meta, ex);
            MarkFailed(entity, $"Command '{meta.Action}' error: {ex.Message}", sw, ex);
            return;
        }
        finally
        {
            if (active is not null) UnregisterActive(active);
            RecordSink(entity, meta); // IEF+ C1：命令完成即增量记录（单写者 = 协调器；任何时刻 Count == 已执行数）
        }

        if (_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var status)
            && status.State == CommandState.Executing)
        {
            MarkFailed(entity, $"Command '{meta.Action}' 执行后未设置最终状态", sw);
            RecordSink(entity, meta); // 结算后再记（finally 中因仍 Executing 被跳过）
            return;
        }

        // 失败熔断（统一口径）：命令自行标记 Failed 也必须停脚本（assert/exec 断言等）。
        ApplyFailureHalt(entity, meta, ctx);

        // 真实推进心跳：命令成功 = 有进度（失败不续命，防假活）。
        if (_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var finalStatus)
            && finalStatus.State == CommandState.Success)
        {
            (ctx?.Termination ?? TerminationScope.Current)?.Beat($"cmd:{meta.Index}");
        }

        // halt 语义：exit/close 请求 → 停止后续命令（对应同步 ProcessEntity）
        if (ctx != null
            && (_entityManager.HasComponent<ExitRequestComponent>(entity)
                || _entityManager.HasComponent<CloseRequestComponent>(entity)))
        {
            ctx.StopRequested = true;
        }
    }

    /// <summary>
    /// 命令级失败熔断（单写者：终止作用域）。命令体可经 <c>SetFailure</c> 自行标记失败而不经
    /// <see cref="MarkFailed"/>，此处统一补齐终止语义；<c>FILEDRIVEN_HALT_ON_FAILURE=off</c> 可回滚。
    /// </summary>
    /// <summary>证据类命令（haltOnFailure=false）：失败只记账、不短路后续（声明面单源，禁硬编码动作名）。</summary>
    private static bool ShouldHaltOnFailure(CommandMetaComponent meta)
        => !InvocationSpecCatalog.TryResolve(meta.Action, meta.Target, out var spec) || spec.HaltOnFailure;

    private void ApplyFailureHalt(Entity entity, CommandMetaComponent meta, CommandPipelineContext? ctx)
    {
        if (!HaltOnFailure) return;

        // 声明面判据：haltOnFailure=false（如 assert 取证）失败不熔断；未声明动作 default-deny（保持 fail-fast）。
        if (!ShouldHaltOnFailure(meta)) return;

        if (!_entityManager.TryGetComponent<CommandStatusComponent>(entity, out var status)
            || status.State != CommandState.Failed)
            return;

        var scope = ctx?.Termination ?? TerminationScope.Current;
        scope?.Terminate(TerminationReason.Failed,
            status.ErrorMessage ?? $"cmd:{meta.Index} failed");
        if (ctx is not null) ctx.StopRequested = true;
    }

    /// <summary>命令启动前的空闲熔断（单命令路径与管线路径共用；idle 超窗即强制退出，不执行该命令）。</summary>
    private bool TryIdleTerminateBeforeRun(Entity entity, CommandPipelineContext? ctx)
    {
        var scope = ctx?.Termination ?? TerminationScope.Current;
        if (scope is not { IsIdleExpired: true }) return false;

        scope.Terminate(TerminationReason.IdleHung, $"命令空闲超过 {scope.IdleWindow}");
        if (ctx is not null) ctx.StopRequested = true;
        _entityManager.SetComponent(entity, new CommandStatusComponent
        {
            State = CommandState.Failed,
            ErrorMessage = $"命令空闲超过 {scope.IdleWindow}，强制退出",
            FailureClass = CommandFailureClass.Timeout
        });
        return true;
    }

    /// <summary>
    /// 脚本命令异常的结构化取证（唯一发射点）：命令体抛出的异常必须以「序号 + action + target + 异常类型 + 完整栈」
    /// 落在日志面，再以结构化失败（MarkFailed → 失败熔断）结束；禁只留一句 ex.Message 让排障靠猜。
    /// </summary>
    internal static void LogCommandException(CommandMetaComponent meta, Exception ex)
    {
        BackEndLog.Log("ScriptCommand_Failed", new
        {
            index = meta.Index,
            action = meta.Action,
            target = meta.Target,
            exceptionType = ex.GetType().FullName,
            stack = ex.ToString()
        });
    }

    private void MarkFailed(Entity entity, string errorMessage, Stopwatch sw, Exception? exception = null)
    {
        sw.Stop();
        _entityManager.SetComponent(entity, new CommandStatusComponent
        {
            State = CommandState.Failed,
            ErrorMessage = errorMessage,
            DurationMs = sw.ElapsedMilliseconds,
            // 命令体抛异常 = 执行异常（产品缺陷面）；无异常但被 MarkFailed 归为断言不达标。
            FailureClass = exception is null ? CommandFailureClass.Assertion : CommandFailureClass.Execution
        });

        // 运行期实时：命令失败（即时出声，而非等整条脚本结束才汇总）
        if (_telemetry is { } tel
            && _entityManager.TryGetComponent<CommandMetaComponent>(entity, out var meta))
        {
            tel.OnCommandFailure(
                meta.Index, meta.RawCommand, meta.Action, meta.Target,
                errorMessage, sw.ElapsedMilliseconds, exception);
        }

        // 失败熔断（fail-fast）：终止作用域 = 单写者；后续命令经 CanExecute/循环条件立即短路。
        if (HaltOnFailure)
            TerminationScope.Current?.Terminate(TerminationReason.Failed, errorMessage);
    }

}
