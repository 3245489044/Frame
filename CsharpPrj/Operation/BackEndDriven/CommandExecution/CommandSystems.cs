
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ECS.Components;
using ECS.Core;
using BackEndDriven.Diagnostics;
using Common.Diagnostics;
using Common.PlaceholderFramework.Core;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.Execution;
using FrameworkAbstractions.WinFormsAbstractions;
using Modules.Parsing.Parsing;
using Modules.Threading;
using Modules.Threading.Settlement;

namespace BackEndDriven.CommandExecution;


public class ParseCommandSystem : CommandSystemBase
{
    public ParseCommandSystem(EntityManager entityManager)
        : base(entityManager, "parse") { }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        SetSuccess(entity);
    }

    public Entity ParseAndCreateEntity(string commandLine, int index)
    {
        try
        {
            var metaCommand = CommandParser.Parse(commandLine);
            if (metaCommand != null)
            {
                return EntityManager.CreateCommandEntity(
                    metaCommand.Action ?? "",
                    metaCommand.Target,
                    metaCommand.Parameters,
                    commandLine,
                    index);
            }

            return EntityManager.CreateParseErrorEntity(
                commandLine, index, $"Failed to parse command: {commandLine}");
        }
        catch (Exception ex)
        {
            return EntityManager.CreateParseErrorEntity(
                commandLine, index, $"Parse error: {ex.Message}");
        }
    }
}


public class EchoSystem : CommandSystemBase
{
    public EchoSystem(EntityManager entityManager)
        : base(entityManager, "echo", "print") { }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        var message = meta.Target ?? "(空)";
        BackEndLog.Log("Command_Echo", new { message });
        SetSuccess(entity, message);
    }
}


public class SleepSystem : CommandSystemBase, IAsyncCommandSystem
{
    /// <summary>声明内等待可见化阈值：≥ 该毫秒数的 sleep/wait 记一条日志，使「脚本显式长等待」在时间线上可见
    /// （短等待为 UI 轮询/布局让位用，保持静默，避免刷屏）。等待本身不属卡死，见
    /// <c>CommandCoordinator.DeclaredWaitGraceMs</c> 的声明内等待豁免。</summary>
    private const int DeclaredWaitLogMinMs = 1000;

    public SleepSystem(EntityManager entityManager)
        : base(entityManager, "sleep", "wait") { }

    /// <summary>同步兼容入口：协调器已改走 <see cref="ExecuteAsync"/>；此处只允许非 UI 线程（等待策略执行判据）。</summary>
    public override void Execute(Entity entity, CommandMetaComponent meta)
        => WinFormsUiWaitPolicy.Instance.GetResult(ExecuteAsync(entity, meta), nameof(SleepSystem));

    /// <summary>
    /// A 线：声明等待改为 await <see cref="Task.Delay(int, CancellationToken)"/>——命令线程恰为 UI 线程时也不再钉死消息泵
    /// （同步 <c>Thread.Sleep</c>/<c>GetResult()</c> 会让「等 UI 稳定」的脚本自锁）。取消语义保持不变。
    /// </summary>
    public Task ExecuteAsync(Entity entity, CommandMetaComponent meta)
        => ExecuteAsync(entity, meta, ExecutionBoundary.Token);

    /// <summary>预算感知：命令级截止令牌优先；未进边界时退回宿主终止令牌（保持宿主关窗可中断）。</summary>
    public async Task ExecuteAsync(Entity entity, CommandMetaComponent meta, CancellationToken cancellationToken)
    {
        if (meta.Target == null || !int.TryParse(meta.Target, out var ms))
        {
            SetFailure(entity, $"sleep: 无效的毫秒数 '{meta.Target}'");
            return;
        }

        if (ms < 0)
        {
            SetFailure(entity, $"sleep: 毫秒数不能为负 ({ms})");
            return;
        }

        // 等待前记录（而非等待后）：卡住现场可立即判定「脚本声明等待 N ms」而非「命令挂死」。
        if (ms >= DeclaredWaitLogMinMs)
        {
            // 明细（Debug）与脚本级总账同源：只有会落明细的等待才计入 count。
            DeclaredWaitLedger.Record(ms);
            BackEndLog.Log("Command_Sleep", new { action = meta.Action, sleepMs = ms });
        }

        // F4.7：可取消等待（宿主终止/窗体关闭即中断），不再用不可取消的 Thread.Sleep。
        // 预算感知：命令级令牌优先；未进边界时才退回宿主终止令牌。
        var token = cancellationToken.CanBeCanceled
            ? cancellationToken
            : (TerminationScope.Current?.Token ?? CancellationToken.None);
        await Task.Delay(ms, token).ConfigureAwait(false);
        SetSuccess(entity);
    }
}


public class CloseSystem : CommandSystemBase
{
    public CloseSystem(EntityManager entityManager)
        : base(entityManager, "close") { }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        EntityManager.AddOrSetComponent(entity, new CloseRequestComponent
        {
            WindowTitle = meta.Target
        });
        SetSuccess(entity);
    }
}


public class ExitSystem : CommandSystemBase
{
    public ExitSystem(EntityManager entityManager)
        : base(entityManager, "exit", "quit") { }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        EntityManager.AddOrSetComponent(entity, new ExitRequestComponent
        {
            Handled = false
        });
        SetSuccess(entity);
    }
}


public class SideloadSystem : CommandSystemBase, IAsyncCommandSystem
{
    public SideloadSystem(EntityManager entityManager)
        : base(entityManager, "sideload")
    {
        // 注入模块日志门面（CommandSystemBase 下沉后不直接依赖 BackEndDriven.Diagnostics）
        CommandLog = BackEndLog.Log;
    }

    /// <summary>同步兼容入口：协调器已改走 <see cref="ExecuteAsync"/>；此处只允许非 UI 线程（等待策略执行判据）。</summary>
    public override void Execute(Entity entity, CommandMetaComponent meta)
        => WinFormsUiWaitPolicy.Instance.GetResult(ExecuteAsync(entity, meta), nameof(SideloadSystem));

    /// <summary>预算感知重载：配置读取是短同步段，不消费令牌——显式声明丢弃，避免接口默认实现再次掩盖。</summary>
    public Task ExecuteAsync(Entity entity, CommandMetaComponent meta, CancellationToken cancellationToken)
        => ExecuteAsync(entity, meta);

    public async Task ExecuteAsync(Entity entity, CommandMetaComponent meta)
    {
        var target = meta.Target;
        if (string.IsNullOrWhiteSpace(target))
        {
            SetFailure(entity, "sideload: 缺少配置文件路径");
            return;
        }

        // Phase B：委托「加载即渲染」服务；未装配（非 GUI/独立命令环境）回退旧读文件行为。
        var renderSvc = AppServiceProvider.Resolve<IConfigLoadRenderService>();
        if (renderSvc == null)
        {
            ReadConfigFile(entity, target, subFolder: "", commandName: "sideload", logEventName: "Command_Sideload");
            return;
        }

        var fullPath = ResolveConfigPath(target, subFolder: "");
        if (fullPath == null || !File.Exists(fullPath))
        {
            // 诊断：配置解析失败不再静默——把解析结果与候选根打日志（此前 SetFailure 只置组件不打印）。
            BackEndLog.Log("Command_Sideload_Config_NotResolved",
                new { target, fullPath });
            SetFailure(entity, $"sideload: 配置文件不存在 '{fullPath ?? target}'");
            return;
        }

        var result = await renderSvc.LoadAndShowAsync(fullPath, new LoadRenderOptions { Show = false })
            .ConfigureAwait(false);
        if (result.Succeeded)
        {
            // 诊断：sideload 渲染成功时也落一条结构化日志（含挂载统计），使「渲染执行 vs 挂载可见」可在日志层核对。
            BackEndLog.Log("Command_Sideload_Render_Succeeded",
                new { scope = result.Scope, configPath = result.ConfigPath, nodeCount = result.NodeCount, hostChildCount = result.HostChildCount });
            SetSuccess(entity, result.ConfigText ?? result.Summary);
        }
        else
        {
            // 诊断：sideload 渲染失败不再静默——把 Error/挂载统计打日志（此前 SetFailure 只置组件不打印）。
            BackEndLog.Log("Command_Sideload_Render_Failed",
                new { scope = result.Scope, configPath = result.ConfigPath, error = result.Error, nodeCount = result.NodeCount, hostChildCount = result.HostChildCount });
            SetFailure(entity, $"sideload: {result.Error ?? "加载失败"}");
        }
    }
}


public class ListSystem : CommandSystemBase
{
    public ListSystem(EntityManager entityManager)
        : base(entityManager, "list", "forms") { }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        try
        {
            var forms = System.Windows.Forms.Application.OpenForms;
            BackEndLog.Log("Command_List", new { count = forms.Count });
            for (int i = 0; i < forms.Count; i++)
            {
                BackEndLog.Log("Command_List_Item", new
                {
                    index = i,
                    text = forms[i].Text,
                    name = forms[i].Name
                });
            }
            SetSuccess(entity);
        }
        catch (Exception ex)
        {
            SetFailure(entity, $"list 失败: {ex.Message}");
        }
    }
}


public class LoadSystem : CommandSystemBase, IAsyncCommandSystem
{
    public LoadSystem(EntityManager entityManager)
        : base(entityManager, "load")
    {
        // 注入模块日志门面（CommandSystemBase 下沉后不直接依赖 BackEndDriven.Diagnostics）
        CommandLog = BackEndLog.Log;
    }

    /// <summary>同步兼容入口：协调器已改走 <see cref="ExecuteAsync"/>；此处只允许非 UI 线程（等待策略执行判据）。</summary>
    public override void Execute(Entity entity, CommandMetaComponent meta)
        => WinFormsUiWaitPolicy.Instance.GetResult(ExecuteAsync(entity, meta), nameof(LoadSystem));

    /// <summary>
    /// 预算感知重载：令牌真正贯通到加载链（旧实现显式丢弃 ⇒ 弃置后仍写回已失效实体，UI-3/UI-9）。
    /// </summary>
    public Task ExecuteAsync(Entity entity, CommandMetaComponent meta, CancellationToken cancellationToken)
        => ExecuteCoreAsync(entity, meta, cancellationToken);

    /// <summary>兼容入口（未携带命令令牌）：退回宿主终止令牌，不写死不可取消（加载链 CancellationToken.None 归零的判据之一）。</summary>
    public Task ExecuteAsync(Entity entity, CommandMetaComponent meta)
        => ExecuteCoreAsync(entity, meta, TerminationScope.Current?.Token ?? CancellationToken.None);

    private async Task ExecuteCoreAsync(Entity entity, CommandMetaComponent meta, CancellationToken cancellationToken)
    {
        var target = meta.Target;
        if (string.IsNullOrWhiteSpace(target))
        {
            SetFailure(entity, "load: 缺少配置文件路径");
            return;
        }

        // Phase B：委托「加载即渲染」服务，modifier=show 语义生效；未装配（非 GUI/独立命令环境）回退旧读文件行为。
        var renderSvc = AppServiceProvider.Resolve<IConfigLoadRenderService>();
        if (renderSvc == null)
        {
            ReadConfigFile(entity, target, subFolder: "JsonConfig", commandName: "load", logEventName: "Command_Load");
            return;
        }

        var fullPath = ResolveConfigPath(target, subFolder: "JsonConfig");
        if (fullPath == null || !File.Exists(fullPath))
        {
            SetFailure(entity, $"load: 配置文件不存在 '{fullPath ?? target}'");
            return;
        }

        var show = meta.Parameters != null
            && meta.Parameters.TryGetValue("modifier", out var modifier)
            && string.Equals(modifier?.ToString(), "show", StringComparison.OrdinalIgnoreCase);

        // 唯一竞速 + 唯一弃置语义：复用 Modules.Threading.BoundedRun（不在此自写 WhenAny）。
        // L3：外层令牌必须进加载链（此前 `_ =>` 直接丢弃，取消只能放弃等待、工作照跑）。
        var run = await BoundedRun.RunAsync(
            ct => renderSvc.LoadAndShowAsync(fullPath, new LoadRenderOptions { Show = show }, ct),
            UiTimeouts.AsyncCommandDefault,
            cancellationToken).ConfigureAwait(false);

        var kind = OutcomeMapping.FromBoundedRunOutcome(run.Kind);
        var settlement = new UiSettlement();
        settlement.Seal(kind);

        if (run.Kind != BoundedRunOutcomeKind.Completed)
        {
            if (kind == CallOutcomeKind.Abandoned)
            {
                // 弃置：工作仍在跑、实体归属可能已失效 ⇒ 禁止任何终态写入，只落可见事实。
                BackEndLog.Log("Command_Load_settlement_blocked", new
                {
                    command = "load",
                    outcome = kind.ToString(),
                    target,
                    budgetMs = (long)UiTimeouts.AsyncCommandDefault.TotalMilliseconds,
                });
                return;
            }

            settlement.TryWrite(() => SetFailure(entity,
                $"load: {kind}（预算 {UiTimeouts.AsyncCommandDefault.TotalSeconds:F0}s）"));
            return;
        }

        var result = run.Value!;

        // Phase A·活动作用域标定：加载成功后，将命令作用域标定为「实际渲染到的 scope」（融入主内容区时为 Content），
        // 命令 get/set/click 据此优先在活动 scope 内寻址，消除「同名控件跨 scope 串扰」（如 clearButton 误中 MainLayout）。
        var scope = result.Scope ?? Path.GetFileNameWithoutExtension(target);
        var scopeCtx = AppServiceProvider.Resolve<IScopeContext>();
        if (scopeCtx != null && !string.IsNullOrWhiteSpace(scope))
        {
            scopeCtx.CurrentScope = scope;
            BackEndLog.Log("Command_Load_ActiveScope", new { scope, configBaseName = Path.GetFileNameWithoutExtension(target) });
        }

        if (result.Succeeded)
        {
            // 保留向后兼容：渲染结果摘要 / 只读原始文本 回写 CommandResultComponent.ResultValue。
            settlement.TryWriteSuccess(() => SetSuccess(entity, result.ConfigText ?? result.Summary));
        }
        else
        {
            // 批 1（L1/L5）：失败文案只由 LoadOutcomeText 生成，命令边界只补「命令名 + 判据码」，
            // 不再把 afterLoad/render/resolve 的真因压成同一句「渲染失败」（D3）。
            settlement.TryWrite(() => SetFailure(entity,
                $"load[{result.Stage ?? "unknown"}/{result.ReasonCode ?? "unknown"}]: {result.Error ?? "加载失败"}"));
        }
    }
}


public class ExecSystem : CommandSystemBase, IAsyncCommandSystem
{
    private readonly IEcsStateAccessor? _stateAccessor;

    public ExecSystem(EntityManager entityManager)
        : base(entityManager, "exec")
    {
        _stateAccessor = AppServiceProvider.Resolve<IEcsStateAccessor>();
    }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        if (!TryParseExec(meta, out var target, out var parameters, out var commandTimeoutMs, out var outputTarget, out var expectedContains, out var expectedJson))
        {
            SetFailure(entity, "exec: 缺少目标函数名");
            return;
        }

        BackEndLog.Log("Command_Exec_Sync", new { function = target, parameters = parameters, timeoutMs = commandTimeoutMs, output = outputTarget });

        try
        {
            // 同步路径（保留）：兼容调用 Execute 的旧调用方。
            var invocation = EventPlatformExecutor.Invoke(target, parameters, commandTimeoutMs, ActiveScope());
            HandleInvocation(entity, target, invocation, outputTarget, expectedContains, expectedJson);
        }
        catch (Exception ex)
        {
            // exec 自行捕获异常：结构化取证必须在此补发，否则异常只剩一句话、无类型无栈。
            CommandSystemCoordinator.LogCommandException(meta, ex);
            BackEndLog.Log("Command_Exec_Error", new { function = target, error = ex.Message });
            SetFailure(entity, $"exec '{target}' 执行异常: {ex.Message}（{ex.GetType().Name}）",
                outcome: CommandOutcome.FunctionFailed,
                failureId: FailureIds.Of("exec-execution", $"{target}|{ex.GetType().Name}"));
        }
    }

    /// <summary>异步路径：await 而非同步阻塞，供长时间异步函数（如 Cline_PoolReady）不钉死命令线程。</summary>
    public Task ExecuteAsync(Entity entity, CommandMetaComponent meta)
        => ExecuteAsync(entity, meta, ExecutionBoundary.Token);

    /// <summary>
    /// 预算感知异步路径：令牌进入 <see cref="ExecutionBoundary"/> 后由下游端口读取；
    /// 函数预算在 <see cref="EventPlatformExecutor"/> 内按边界剩余值收紧（只允许更小）。
    /// </summary>
    public async Task ExecuteAsync(Entity entity, CommandMetaComponent meta, CancellationToken cancellationToken)
    {
        if (!TryParseExec(meta, out var target, out var parameters, out var commandTimeoutMs, out var outputTarget, out var expectedContains, out var expectedJson))
        {
            SetFailure(entity, "exec: 缺少目标函数名");
            return;
        }

        BackEndLog.Log("Command_Exec_Sync", new { function = target, parameters = parameters, timeoutMs = commandTimeoutMs, output = outputTarget });

        try
        {
            var invocation = await EventPlatformExecutor.InvokeAsync(target, parameters, commandTimeoutMs, ActiveScope())
                .ConfigureAwait(false);
            HandleInvocation(entity, target, invocation, outputTarget, expectedContains, expectedJson);
        }
        catch (Exception ex)
        {
            // exec 自行捕获异常：结构化取证必须在此补发，否则异常只剩一句话、无类型无栈。
            CommandSystemCoordinator.LogCommandException(meta, ex);
            BackEndLog.Log("Command_Exec_Error", new { function = target, error = ex.Message });
            SetFailure(entity, $"exec '{target}' 执行异常: {ex.Message}（{ex.GetType().Name}）",
                outcome: CommandOutcome.FunctionFailed,
                failureId: FailureIds.Of("exec-execution", $"{target}|{ex.GetType().Name}"));
        }
    }

    /// <summary>
    /// 命令活动渲染作用域（与 EcsStateAccessor 的命令寻址用同一枚 <see cref="IScopeContext"/>）。
    /// <para>exec 的输出控件（如 statusLabel）在活动 scope 内；不传 scope 会让 FunctionExecuted 事件
    /// 带空作用域，重渲染桥只能走「重判/兜底/失败」三级，UI 永不反映命令结果（Engine_Stop 即此契约错）。</para>
    /// </summary>
    private static string ActiveScope()
        => AppServiceProvider.Resolve<IScopeContext>()?.CurrentScope ?? string.Empty;

    /// <summary>解析 exec 参数（目标函数名 + 命令级元数据 + 函数参数）。命令级元数据（timeout/output/expectedContains）用于本命令层，不传入函数。</summary>
    private static bool TryParseExec(
        CommandMetaComponent meta,
        out string target,
        out Dictionary<string, object?> parameters,
        out int? commandTimeoutMs,
        out string? outputTarget,
        out string? expectedContains,
        out string? expectedJson)
    {
        target = meta.Target;
        parameters = new Dictionary<string, object?>();
        commandTimeoutMs = null;
        outputTarget = null;
        expectedContains = null;
        expectedJson = null;
        if (string.IsNullOrWhiteSpace(target))
            return false;

        if (meta.Parameters != null)
        {
            foreach (var kvp in meta.Parameters)
            {
                // 保留 null 值以表达"参数未提供"，不吞成空串（原 ?? string.Empty 丢失缺省语义——R:3.4）。
                parameters[kvp.Key] = kvp.Value;
            }
        }

        // 命令级预算：提取 timeout（命令级元数据，非函数参数），覆盖 EventPlatformExecutor 的 30s 默认
        // （如 Cline_PoolReady 预热需 >56s 冷启动，否则被 30s 默认掐断）。
        if (parameters.TryGetValue("timeout", out var timeoutRaw)
            && int.TryParse(timeoutRaw?.ToString(), out var timeoutVal) && timeoutVal > 0)
        {
            commandTimeoutMs = timeoutVal;
            parameters.Remove("timeout");
        }

        // 命令级输出目标：提取 output（命令级元数据，非函数参数），把函数结果回写指定控件。
        if (parameters.TryGetValue("output", out var outputRaw) && outputRaw != null
            && !string.IsNullOrWhiteSpace(outputRaw.ToString()))
        {
            outputTarget = outputRaw.ToString();
            parameters.Remove("output");
        }

        // 命令级结果断言：提取 expectedContains（命令级元数据，非函数参数）——对函数返回文本做包含断言（结果级 fail-fast，
        // 解决「函数返回即 success 但业务未达标仍全绿」假阳性；区别于 assert text-contains 的控件文本断言，免依赖控件覆盖语义）。
        // 语义：空期望（恒真）拒绝、失配 SetFailure（同 AssertTextContains，防静默通过）。null=未提供，空串=提供但非法。
        // 期望判据解析单源（ExpectationSpec）：本命令只认 expectedContains（结果断言，无状态别名）。
        // null = 未提供（不视为空期望）；提供但为空串 ⇒ 交结果断言按空期望拒绝。
        if (parameters.ContainsKey("expectedContains"))
        {
            if (ExpectationSpec.TryResolve(parameters, ExpectationSpec.ExecKeys, out var expectedValue))
                expectedContains = expectedValue;
            else
                parameters.Remove("expectedContains");
        }

        // IEF+ D1：命令级结果断言 expect-json（极小文法：field=value / field!=value / field in (a,b)）——
        // 对函数返回的 JSON 文本做字段断言（强判据，替代「文本 + sleep」）；非法文法即 fail-fast。
        if ((parameters.TryGetValue("expect-json", out var ejRaw) || parameters.TryGetValue("expectJson", out ejRaw)) && ejRaw != null)
        {
            expectedJson = ejRaw.ToString();
            parameters.Remove("expect-json");
            parameters.Remove("expectJson");
        }

        return true;
    }

    private void HandleInvocation(
        Entity entity,
        string target,
        EventPlatformInvocation invocation,
        string? outputTarget,
        string? expectedContains,
        string? expectedJson)
    {
        if (!invocation.PlatformAvailable)
        {
            BackEndLog.Log("Command_Exec_Failed", new { function = target, error = invocation.Error });
            // E9：失败不清空输出控件（清空即销毁现场证据）；失败原因由本行日志承载。
            SetFailure(entity, $"exec '{target}' 失败: {invocation.Error}",
                outcome: CommandOutcome.FunctionFailed,
                failureId: FailureIds.Of("exec-execution", $"{target}|platform-unavailable"));
            return;
        }

        var result = invocation.Result!;
        if (result.IsSuccess)
        {
            // output 一致语义：函数结果先回写目标控件（唯一经 OutputTargetWriter，E10 单写者）。
            // 使后续 expectedContains 失配现场在 GUI 上可见（证据保留）。
            if (!string.IsNullOrWhiteSpace(outputTarget) && result.Output != null)
            {
                OutputTargetWriter.Write(_stateAccessor, outputTarget, result.Output.ToString());
            }

            // 结果级内容断言（expectedContains，可选用）：对函数返回文本做包含校验（忽略大小写）。
            // 失配/空期望 → SetFailure fail-fast，杜绝「函数返回即 success 但业务未达标仍全绿」。
            var actualOutput = result.Output?.ToString() ?? string.Empty;
            // M1：事实信封（command-result-v1）参与断言时，expectedContains 只看 Facts 文本，
            // 不对 HTML/视图投影做子串匹配（禁 HTML 成为断言载体）。
            actualOutput = UnwrapEnvelopeFactsText(actualOutput) ?? actualOutput;
            if (expectedContains != null)
            {
                if (ExpectationSpec.TryRejectEmpty(expectedContains, ExpectationSpec.ExecKeys, out var emptyExpectationError))
                {
                    var emptyFailureId = FailureIds.Of("exec-expected-contains", $"{target}|{expectedContains}");
                    FailureRefsArtifact.WriteOnce(emptyFailureId,
                        $"function={target}\nexpectedContains={expectedContains}\nactual=\n{actualOutput}");
                    BackEndLog.Log("Command_Exec_ExpectedContains_Mismatch",
                        new { function = target, expectedContains, preview = FailurePreview.Of(actualOutput), failureId = emptyFailureId, note = emptyExpectationError });
                    // E9：断言失配不清空输出控件（保留证据）。
                    SetFailure(entity, $"exec '{target}' 结果断言失败: {emptyExpectationError}",
                        failureId: emptyFailureId);
                    return;
                }

                if (actualOutput.IndexOf(expectedContains, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    // 失败信封单源（L1）：同一失败只派生一个 id，全文只落一次 failureRefs artifact，
                    // 日志行仅带 ≤300 字预览（不再把整段 actual 内联进 Warning）。
                    var mismatchFailureId = FailureIds.Of("exec-expected-contains", $"{target}|{expectedContains}");
                    FailureRefsArtifact.WriteOnce(mismatchFailureId,
                        $"function={target}\nexpectedContains={expectedContains}\nactual=\n{actualOutput}");
                    BackEndLog.Log("Command_Exec_ExpectedContains_Mismatch",
                        new { function = target, expectedContains, preview = FailurePreview.Of(actualOutput), failureId = mismatchFailureId });
                    // E9：断言失配不清空输出控件（保留证据）。
                    SetFailure(entity,
                        $"exec '{target}' 结果断言失败: 函数返回文本不含期望子串 '{expectedContains}' — 实际 '{LogTextTruncation.TruncateForLog(actualOutput)}'",
                        failureId: mismatchFailureId);
                    return;
                }

                BackEndLog.Log("Command_Exec_ExpectedContains_Match",
                    new { function = target, expectedContains });
            }

            // IEF+ D1：结果级 JSON 字段断言（expect-json 极小文法，可选）：失配/非法文法 → fail-fast。
            if (expectedJson != null)
            {
                if (!TryEvaluateExpectJson(expectedJson, actualOutput, out var jsonError))
                {
                    BackEndLog.Log("Command_Exec_ExpectJson_Mismatch",
                        new { function = target, expectJson = expectedJson, error = jsonError, actual = LogTextTruncation.TruncateForLog(actualOutput) });
                    // E9：断言失配不清空输出控件（保留证据）。
                    var jsonFailureId = FailureIds.Of("exec-expect-json", $"{target}|{expectedJson}");
                    SetFailure(entity, $"exec '{target}' 结果断言失败 (expect-json): {jsonError}",
                        failureId: jsonFailureId);
                    return;
                }
                BackEndLog.Log("Command_Exec_ExpectJson_Match",
                    new { function = target, expectJson = expectedJson });
            }

            BackEndLog.Log("Command_Exec_Success",
                new { function = target, result = LogTextTruncation.TruncateForLog(result.Output) });
            SetSuccess(entity, result.Output);
        }
        else
        {
            BackEndLog.Log("Command_Exec_Failed",
                new { function = target, error = result.ErrorMessage });
            // E9：失败不清空输出控件（保留证据）。
            SetFailure(entity, $"exec '{target}' 失败: {result.ErrorMessage}",
                outcome: CommandOutcome.FunctionFailed,
                failureId: FailureIds.Of("exec-execution", $"{target}|{result.ErrorMessage}"));
        }
    }

    /// <summary>
    /// IEF+ D1：expect-json 极小文法求值——仅允许 <c>field=value</c> / <c>field!=value</c> / <c>field in (a,b)</c>；
    /// 非法文法 / 非 JSON / 字段缺失 / 失配 ⇒ false + error（禁演化成通用表达式引擎，风险 R5）。
    /// </summary>
    private static bool TryEvaluateExpectJson(string grammar, string actualJson, out string error)
    {
        error = string.Empty;
        var text = grammar?.Trim() ?? string.Empty;
        if (text.Length == 0) { ExpectationSpec.TryRejectEmpty(string.Empty, ExpectationSpec.ExpectJsonKeys, out error); return false; }

        var m = Regex.Match(text, @"^(?<field>[A-Za-z0-9_.]+)\s*(?<op>!=|=|in|~=)\s*(?<rhs>.+)$");
        if (!m.Success)
        {
            error = $"非法 expect-json 文法 '{text}'（仅允许 field=value / field!=value / field in (a,b) / field~=substring）";
            return false;
        }

        var field = m.Groups["field"].Value;
        var op = m.Groups["op"].Value;
        var rhs = m.Groups["rhs"].Value.Trim();

        string actual;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(actualJson) ? "{}" : actualJson);
            if (!TryReadJsonPath(doc.RootElement, field, out var value))
            {
                error = $"结果 JSON 不含字段 '{field}'";
                return false;
            }
            actual = value ?? string.Empty;
        }
        catch (JsonException ex)
        {
            error = $"结果非 JSON: {ex.Message}";
            return false;
        }

        if (op == "~=")
        {
            var needle = rhs.Trim('"');
            if (needle.Length == 0) { error = $"非法 ~= 文法 '{rhs}'（子串不得为空）"; return false; }
            if (actual.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
            {
                error = $"字段 '{field}'='{actual}' 不含子串 '{needle}'";
                return false;
            }
            return true;
        }

        if (op == "in")
        {
            if (rhs.Length < 2 || rhs[0] != '(' || rhs[rhs.Length - 1] != ')')
            {
                error = $"非法 in 文法 '{rhs}'（须为 (a,b)）";
                return false;
            }
            var items = rhs.Substring(1, rhs.Length - 2)
                .Split(',').Select(s => s.Trim().Trim('"')).Where(s => s.Length > 0).ToArray();
            if (!items.Contains(actual, StringComparer.OrdinalIgnoreCase))
            {
                error = $"字段 '{field}'='{actual}' 不在集合 ({string.Join(",", items)})";
                return false;
            }
            return true;
        }

        var expected = rhs.Trim('"');
        var equals = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        if (op == "=" && !equals) { error = $"字段 '{field}'='{actual}' != '{expected}'"; return false; }
        if (op == "!=" && equals) { error = $"字段 '{field}' 不应等于 '{expected}'（实际 '{actual}'）"; return false; }
        return true;
    }

    /// <summary>
    /// 若输出是 <c>command-result-v1</c> 信封，取 <c>facts.text</c>（其次 <c>facts.summary</c>）作为文本断言面；
    /// 非信封 ⇒ null（调用方保留原文本）。这不是第二套解析，只是窄化“可断言面”。
    /// </summary>
    private static string? UnwrapEnvelopeFactsText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("schema", out var schema)
                || schema.ValueKind != JsonValueKind.String
                || !string.Equals(schema.GetString(), "command-result-v1", StringComparison.Ordinal))
            {
                return null;
            }

            if (!root.TryGetProperty("facts", out var facts) || facts.ValueKind != JsonValueKind.Object)
                return string.Empty;
            if (facts.TryGetProperty("text", out var textValue) && textValue.ValueKind == JsonValueKind.String)
                return textValue.GetString() ?? string.Empty;
            if (facts.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.String)
                return summary.GetString() ?? string.Empty;
            return string.Empty;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>按点分路径读取 JSON 字段（仅对象层；缺失 ⇒ false）。</summary>
    private static bool TryReadJsonPath(JsonElement root, string path, out string? value)
    {
        value = null;
        var current = root;
        foreach (var seg in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(seg, out current))
                return false;
        }
        value = current.ValueKind == JsonValueKind.String ? current.GetString() : current.ToString();
        return true;
    }
}


public class ShowSystem : CommandSystemBase
{
    public ShowSystem(EntityManager entityManager)
        : base(entityManager, "show") { }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        BackEndLog.Log("Command_Show", new { message = meta.Target ?? "(空)" });
        SetSuccess(entity);
    }
}


public class LookSystem : CommandSystemBase
{
    public LookSystem(EntityManager entityManager)
        : base(entityManager, "look") { }

    public override void Execute(Entity entity, CommandMetaComponent meta)
    {
        BackEndLog.Log("Command_Look", new { target = meta.Target ?? "(空)" });
        SetSuccess(entity);
    }
}