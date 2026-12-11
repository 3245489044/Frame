#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Modules.Threading;
using Modules.Threading.Settlement;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.WinFormsAbstractions;
using FrontEndDriven.ControlInteraction.Output;
using FrontEndDriven.Diagnostics;
using FrontEndDriven.Eventing;
using Share.EventBindingOrchestrator.Abstractions;
using Share.EventBindingOrchestrator.Execution;
using Share.EventBindingOrchestrator.Invocation;
using Share.StateManagement;
using TConfig;

namespace FrontEndDriven.Lifecycle;

/// <summary>
/// 批量执行结论（B3：逐条 optional）。
/// <para><see cref="RequiredWorst"/> 决定 load 是否否决；<see cref="OptionalWorst"/> / <see cref="OptionalFailures"/>
/// 只降级不否决——但必须可见（L4：降级是一等结果，不是日志脚注）。</para>
/// </summary>
public sealed record InitBatchResult(
    CallOutcomeKind RequiredWorst,
    CallOutcomeKind OptionalWorst,
    IReadOnlyList<string> OptionalFailures)
{
    public static readonly InitBatchResult Completed =
        new(CallOutcomeKind.Completed, CallOutcomeKind.Completed, Array.Empty<string>());

    public bool RequiredFailed => RequiredWorst != CallOutcomeKind.Completed;

    public bool HasOptionalFailure => OptionalFailures.Count > 0;

    /// <summary>无逐条策略的通道（裸函数名批 / 生命周期钩子批）适配：整体视为必需。</summary>
    public static InitBatchResult FromSingle(CallOutcomeKind kind)
        => kind == CallOutcomeKind.Completed
            ? Completed
            : new InitBatchResult(kind, CallOutcomeKind.Completed, Array.Empty<string>());
}

/// <summary>
/// <summary>内容未产出通知（P4：失败必须经唯一出口可见，不得只落日志）。</summary>
public sealed record ContentFailureNotice(string Scope, string ReasonCode, string Stage, string Detail);/// 通用初始化命令执行器（框架级单一实现）：统一 <c>initCommands</c> 与 <c>lifecycle.onAfterLoad</c> 两条命令通道。
/// 命令形态与「命令执行」同构 = 动词/符号 + 命名参数 + 输出目标：
///   - 裸函数名 → 经统一函数通道执行（旧 initCommandMode="function" 语义）；
///   - `exec &lt;符号&gt; [k=v...] [output=&lt;Control&gt;]` → 符号解析 + 命名参数 + 输出写回
///     （`_stepSelector` 形态走工作流路径；函数未命中回退工作流路径）。
/// 消除「initCommands 支持 exec / lifecycle 只支持裸名」的双轨差异：两者共用本实现。
/// </summary>
public static class InitCommandExecutor
{
    /// <summary>失败出口（宿主装配期挂接；缺失 ⇒ 可见化诊断，不静默）。</summary>
    public static Action<ContentFailureNotice>? FailureOutlet { get; set; }

    private static void PublishFailure(string scope, string reasonCode, string stage, string detail)
    {
        var outlet = FailureOutlet;
        if (outlet is null)
        {
            FrontEndDrivenLog.Log("InitCommandExecutor_failure_outlet_missing",
                new { scope, reasonCode, stage });
            return;
        }

        try
        {
            outlet(new ContentFailureNotice(scope, reasonCode, stage, detail));
        }
        catch (Exception ex)
        {
            FrontEndDrivenLog.Log("InitCommandExecutor_failure_outlet_error",
                new { scope, error = ex.Message, exceptionType = ex.GetType().FullName });
        }
    }
    /// <summary>
    /// 批量执行命令条目（逐条执行；单条异常不阻断后续条目）。
    /// <para>返回值 = 本次批量中**最差**结局：调用方据此决定 load 是否成功
    /// （禁把「执行失败」折叠成日志后仍报成功，见 U6）。</para>
    /// </summary>
    public static async Task<CallOutcomeKind> ExecuteAllAsync(EventPlatform? platform, IEnumerable<string>? commands, string scope,
        CancellationToken cancellationToken = default)
    {
        if (platform is null || commands is null)
            return CallOutcomeKind.Completed;

        var worst = CallOutcomeKind.Completed;
        foreach (var raw in commands)
        {
            // L3 取消短路：预算/命令取消后不再逐条发起（此前会继续跑到最后一条，把取消拖成超时）。
            if (cancellationToken.IsCancellationRequested)
            {
                FrontEndDrivenLog.Log("InitCommandExecutor_cancelled",
                    new { scope, command = raw, loadStages = LoadSession.DescribeStages() });
                return Worse(worst, CallOutcomeKind.Canceled);
            }

            var entry = raw?.Trim();
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            try
            {
                var kind = await ExecuteAsync(platform, entry, scope).ConfigureAwait(false);
                worst = Worse(worst, kind);
                if (kind == CallOutcomeKind.Completed)
                {
                    FrontEndDrivenLog.Log("InitCommandExecutor_ok", new { scope, command = entry });
                }
                else
                {
                    FrontEndDrivenLog.Log("InitCommandExecutor_failed",
                        new
                        {
                            scope,
                            command = entry,
                            outcome = kind.ToString(),
                            loadStages = LoadSession.DescribeStages(),
                        });
                }
            }
            catch (Exception ex)
            {
                worst = Worse(worst, CallOutcomeKind.Failed);
                PublishFailure(scope, "init-command-exception", "init-command", entry);
                FrontEndDrivenLog.Log("InitCommandExecutor_error",
                    new { scope, command = entry, error = ex.Message, exceptionType = ex.GetType().FullName });
            }
        }

        return worst;
    }

    /// <summary>
    /// 批量执行结构化命令（B3：带 <c>requires</c> 相位门 + 逐条 <c>optional</c>）。未达前置 ⇒ 登记 pending
    /// 待相位跃迁后幂等重放；达前置 ⇒ 立即执行（单条异常不阻断后续）。
    /// <para>逐条策略取代全局 <c>InitCommandFailureIsFatal</c>：必需条目失败进
    /// <see cref="InitBatchResult.RequiredWorst"/>（可否决加载），可选条目失败只进
    /// <see cref="InitBatchResult.OptionalFailures"/>（降级可见、不否决加载）。</para>
    /// </summary>
    public static async Task<InitBatchResult> ExecuteSpecsAsync(EventPlatform? platform, IEnumerable<InitCommandSpec>? specs, string scope,
        CancellationToken cancellationToken = default)
    {
        if (platform is null || specs is null)
            return InitBatchResult.Completed;

        var requiredWorst = CallOutcomeKind.Completed;
        var optionalWorst = CallOutcomeKind.Completed;
        var optionalFailures = new List<string>();

        foreach (var spec in specs)
        {
            // L3 取消短路：预算/命令取消后不再发起后续条目，也不把 pending 留给已取消的加载。
            if (cancellationToken.IsCancellationRequested)
            {
                FrontEndDrivenLog.Log("InitCommandExecutor_cancelled",
                    new { scope, command = spec?.Exec, loadStages = LoadSession.DescribeStages() });
                return new InitBatchResult(Worse(requiredWorst, CallOutcomeKind.Canceled), optionalWorst, optionalFailures);
            }

            if (spec is null || string.IsNullOrWhiteSpace(spec.Exec))
                continue;

            var entry = ComposeEntry(spec);
            var optional = spec.Optional == true;

            if (!InitCommandGate.IsSatisfied(spec.Requires))
            {
                var requires = spec.Requires!;
                // 取消令牌随 pending 捕获：加载已取消时重放必须短路返回，不得在失效 UI 上跑初始化（D13）。
                InitCommandGate.RegisterPending(requires, () =>
                    cancellationToken.IsCancellationRequested
                        ? Task.FromResult(CallOutcomeKind.Canceled)
                        : ExecuteAsync(platform, entry, scope));
                FrontEndDrivenLog.Log("InitCommandExecutor_pending",
                    new { scope, command = entry, requires = string.Join(",", requires), optional });
                continue;
            }

            CallOutcomeKind kind;
            try
            {
                kind = await ExecuteAsync(platform, entry, scope).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                kind = CallOutcomeKind.Failed;
                PublishFailure(scope, "init-command-exception", "init-command", entry);
                FrontEndDrivenLog.Log("InitCommandExecutor_error",
                    new { scope, command = entry, error = ex.Message, exceptionType = ex.GetType().FullName });
            }

            if (kind == CallOutcomeKind.Completed)
                continue;

            if (optional)
            {
                optionalWorst = Worse(optionalWorst, kind);
                optionalFailures.Add($"{spec.Exec}:{kind}");
                FrontEndDrivenLog.Log("InitCommandExecutor_optional_failed",
                    new { scope, command = entry, outcome = kind.ToString(), loadStages = LoadSession.DescribeStages() });
                continue;
            }

            requiredWorst = Worse(requiredWorst, kind);
            FrontEndDrivenLog.Log("InitCommandExecutor_failed",
                new { scope, command = entry, outcome = kind.ToString(), loadStages = LoadSession.DescribeStages() });
        }

        return new InitBatchResult(requiredWorst, optionalWorst, optionalFailures);
    }

    /// <summary>由结构化声明组装命令串（补 `exec ` 前缀 + 追加 `output=` 目标；已含则原样）。</summary>
    private static string ComposeEntry(InitCommandSpec spec)
    {
        var exec = spec.Exec.Trim();
        if (!exec.StartsWith("exec ", StringComparison.OrdinalIgnoreCase))
            exec = "exec " + exec;

        if (!string.IsNullOrWhiteSpace(spec.Output)
            && exec.IndexOf("output=", StringComparison.OrdinalIgnoreCase) < 0)
        {
            exec += " output=" + spec.Output;
        }

        return exec;
    }

    /// <summary>执行单条命令：`exec ...` 走 exec 解析；否则按裸函数名执行。返回该条命令的结局。</summary>
    public static async Task<CallOutcomeKind> ExecuteAsync(IEventPlatform platform, string entry, string scope)
    {
        var command = (entry ?? string.Empty).Trim();
        if (command.Length == 0)
            return CallOutcomeKind.Completed;

        if (command.StartsWith("exec ", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecuteExecAsync(platform, command, scope).ConfigureAwait(false);
        }

        var budgetMs = (int)UiTimeouts.AfterLoadCap.TotalMilliseconds;
        var result = await platform.InvokeFunctionAsync(command,
            source: "LifecycleHook", timeoutMs: budgetMs, scope: scope).ConfigureAwait(false);
        return MapInvocation(result.Outcome);
    }

    private static async Task<CallOutcomeKind> ExecuteExecAsync(IEventPlatform platform, string entry, string scope)
    {
        // 唯一分词实现（D2 收敛）：引号感知分词，与命令条（UIToolbox.ParseCommandLine）共用。
        var tokens = CommandLineTokenizer.Tokenize(entry);
        if (tokens.Count < 2)
            return CallOutcomeKind.Failed;

        var symbol = tokens[1];
        var (namedParams, hasStepSelector, outputTarget) = ParseExecParams(tokens.Skip(2));

        // 工作流形态（显式 _stepSelector）直走 ExecuteWorkflow；其余先按函数解析，失败再回退工作流路径。
        if (hasStepSelector)
        {
            return await ExecuteWorkflowAsync(platform, symbol, namedParams, scope).ConfigureAwait(false);
        }

        var result = await platform.InvokeFunctionAsync(symbol, namedParams,
            source: "LifecycleHook", timeoutMs: (int)UiTimeouts.AfterLoadCap.TotalMilliseconds, scope: scope).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            // exec <Func> output=<Control> 写回函数结果（SKILL 语义：执行函数并写回控件）。
            if (!string.IsNullOrWhiteSpace(outputTarget))
                WriteOutput(outputTarget, result.Output);
            return CallOutcomeKind.Completed;
        }

        if (!TryGetWorkflowFallbackReason(result, out var fallbackReason))
        {
            // 执行、参数绑定、契约、超时、渲染等真实失败不得再执行一次工作流（避免副作用重复与错误掩盖）。
            FrontEndDrivenLog.Log("InitCommandExecutor_function_failed",
                new
                {
                    scope,
                    symbol,
                    outcome = result.Outcome,
                    errorCode = result.ErrorCode,
                    error = result.ErrorMessage,
                    elapsedMs = result.ElapsedMs,
                    // D21：超时行必须能回答「最后完成段是什么」——阶段轨迹由加载会话统一采集。
                    loadStages = LoadSession.DescribeStages(),
                });
            return MapInvocation(result.Outcome);
        }

        FrontEndDrivenLog.Log("InitCommandExecutor_workflow_fallback",
            new { scope, symbol, reason = fallbackReason });
        return await ExecuteWorkflowAsync(platform, symbol, namedParams, scope).ConfigureAwait(false);
    }

    /// <summary>
    /// 只有“符号未找到/不可作为函数执行”才允许回退到同名工作流；超时、取消、参数/契约/执行失败一律不回退。
    /// 错误码是唯一判据，禁止匹配本地化错误文本。
    /// </summary>
    public static bool TryGetWorkflowFallbackReason(FunctionCallFacadeResult result, out string reason)
    {
        if (!result.IsSuccess
            && result.Outcome == InvocationOutcome.FunctionFault
            && (string.Equals(result.ErrorCode, ExecutionErrorCodes.FunctionNotFound, StringComparison.Ordinal)
                || string.Equals(result.ErrorCode, ExecutionErrorCodes.FunctionNotExecutable, StringComparison.Ordinal)))
        {
            reason = result.ErrorCode!;
            return true;
        }

        reason = string.Empty;
        return false;
    }

    /// <summary>经统一函数通道执行工作流（ExecuteWorkflow，input 组装为 JSON 以携带 _stepSelector 等命名参数）。</summary>
    private static async Task<CallOutcomeKind> ExecuteWorkflowAsync(
        IEventPlatform platform, string workflowName, Dictionary<string, object?> namedParams, string scope)
    {
        var input = namedParams.Count > 0 ? JsonSerializer.Serialize(namedParams) : "{}";

        var result = await platform.InvokeFunctionAsync("ExecuteWorkflow",
            new Dictionary<string, object?>
            {
                ["workflowName"] = workflowName,
                ["input"] = input
            },
            source: "LifecycleHook", timeoutMs: (int)UiTimeouts.AfterLoadCap.TotalMilliseconds, scope: scope).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            FrontEndDrivenLog.Log("InitCommandExecutor_workflow_failed",
                new { scope, workflowName, error = result.ErrorMessage });
        }

        return MapInvocation(result.Outcome);
    }

    /// <summary>
    /// 框架调用终态 → 对外等待结局（唯一转换点；新增 <see cref="InvocationOutcome"/> 成员必须显式补分支，
    /// 未知值落 Failed 而不是静默当成功）。
    /// </summary>
    private static CallOutcomeKind MapInvocation(InvocationOutcome outcome) => outcome switch
    {
        InvocationOutcome.Completed => CallOutcomeKind.Completed,
        InvocationOutcome.Cancelled => CallOutcomeKind.Canceled,
        InvocationOutcome.FrameworkTimedOut => CallOutcomeKind.TimedOut,
        InvocationOutcome.FrameworkIdleHung => CallOutcomeKind.TimedOut,
        InvocationOutcome.FunctionFault => CallOutcomeKind.Failed,
        InvocationOutcome.FrameworkFault => CallOutcomeKind.Failed,
        InvocationOutcome.ReconcileFault => CallOutcomeKind.Failed,
        InvocationOutcome.SignalLost => CallOutcomeKind.Failed,
        _ => CallOutcomeKind.Failed,
    };

    /// <summary>取两结局中较严重者（批量汇总结论用；Completed 最轻）。</summary>
    private static CallOutcomeKind Worse(CallOutcomeKind left, CallOutcomeKind right)
        => Rank(left) >= Rank(right) ? left : right;

    private static int Rank(CallOutcomeKind kind) => kind switch
    {
        CallOutcomeKind.Completed => 0,
        CallOutcomeKind.Canceled => 1,
        CallOutcomeKind.TimedOut => 2,
        CallOutcomeKind.Failed => 3,
        CallOutcomeKind.Abandoned => 4,
        CallOutcomeKind.InFlight => 5,
        _ => 3,
    };

    /// <summary>解析 exec 参数：k=v 命名参数；`output=` 单独提取为输出目标控件；识别 _stepSelector 形态。</summary>
    private static (Dictionary<string, object?> NamedParams, bool HasStepSelector, string? OutputTarget) ParseExecParams(IEnumerable<string> tokens)
    {
        var namedParams = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var hasStepSelector = false;
        string? outputTarget = null;

        foreach (var tok in tokens)
        {
            if (tok.StartsWith("output=", StringComparison.OrdinalIgnoreCase))
            {
                outputTarget = tok.Substring("output=".Length);
                continue;
            }

            var eq = tok.IndexOf('=');
            if (eq <= 0)
                continue;

            var key = tok.Substring(0, eq);
            var value = tok.Substring(eq + 1);
            namedParams[key] = value;
            if (string.Equals(key, "_stepSelector", StringComparison.OrdinalIgnoreCase))
                hasStepSelector = true;
        }

        return (namedParams, hasStepSelector, outputTarget);
    }

    /// <summary>
    /// 将命令的函数结果写回 output=&lt;Control&gt; 目标控件。经 IEcsStateAccessor（与 set 命令/按钮写回同源），
    /// 写 ECS 真源并投影物理控件，get 可读到。
    /// 类型归一由 <see cref="OutputLanding.Classify"/> 单点裁决（与事件绑定通道同一分类器）：string 直写、
    /// IControlValue 走 Serialize（listview 多行填充）、无产物不写、非文本产物显式记日志（不再静默跳过）。
    /// </summary>
    public static void WriteOutput(string controlName, object? output)
    {
        var accessor = AppServiceProvider.Resolve<IEcsStateAccessor>();
        if (accessor == null)
        {
            FrontEndDrivenLog.Log("InitCommandExecutor_output_no_accessor", new { controlName });
            return;
        }

        var payload = OutputLanding.Classify(output);
        if (payload.Kind == OutputKind.Text)
        {
            accessor.SetValue(controlName, payload.Text);
            return;
        }

        // Empty = 无产物（null/空文本）：无写语义，不落控件也不计失败。
        if (payload.Kind == OutputKind.Empty)
        {
            return;
        }

        FrontEndDrivenLog.Log("InitCommandExecutor_output_skipped",
            new { controlName, type = output?.GetType().FullName });
    }
}
