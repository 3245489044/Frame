#nullable enable

using System.Linq;
using ECS.Components;
using ECS.Core;
using Modules.Parsing.Invocation;
using Modules.Threading;
using BackEndDriven.Diagnostics;
using FrameworkAbstractions.ComponentRegistry;
using FrameworkAbstractions.WinFormsAbstractions;
using Share.EventBindingOrchestrator.Invocation;

namespace BackEndDriven.CommandExecution;

/// <summary>
/// wait-until 命令（B6·有界轮询，替代固定 sleep）：按 interval 周期调用探测函数，
/// 直到其返回文本包含 expectedContains 或到达 timeout；命中后把最后一次文本回写 output 控件。
/// <para>
/// 语义（对齐设计单 §B6）：<c>wait-until &lt;probeFn&gt; expectedContains=&lt;text&gt; timeout=&lt;ms&gt; interval=&lt;ms&gt; [output=&lt;control&gt;]</c>；
/// 失败必须落在强判据（超时 + 最后一次文本可见），而非「没跑完」。固定 sleep 由
/// <c>Check-ScriptNoFixedSleep.ps1</c> 拦截。
/// </para>
/// <para>探测函数 = 只读生产者（如 conversation/history）；本命令只调用、不写业务状态。</para>
/// </summary>
public class WaitUntilSystem : CommandSystemBase, IAsyncCommandSystem
{
    /// <summary>默认总预算（真实 LLM/daemon 链路 ≥ 固定 sleep 90000 的历史实测上界）；缺省单源 = 调用面声明表。</summary>
    public static readonly int DefaultTimeoutMs = InvocationSpecCatalog.DefaultTimeoutMs ?? 300_000;

    /// <summary>默认轮询间隔（只读探测，避免高频打库）。</summary>
    public const int DefaultIntervalMs = 2_000;

    private readonly IEcsStateAccessor? _stateAccessor;

    public WaitUntilSystem(EntityManager entityManager)
        : base(entityManager, "wait-until", "waituntil")
    {
        _stateAccessor = AppServiceProvider.Resolve<IEcsStateAccessor>();
    }

    /// <summary>同步路径（legacy 调用方）委托异步实现；主脚本路径走非阻塞异步。</summary>
    public override void Execute(Entity entity, CommandMetaComponent meta)
        => WinFormsUiWaitPolicy.Instance.GetResult(ExecuteAsync(entity, meta), nameof(WaitUntilSystem));

    public Task ExecuteAsync(Entity entity, CommandMetaComponent meta)
        => ExecuteCoreAsync(entity, meta, CancellationToken.None);

    /// <summary>预算感知重载：命令级 deadline 的取消令牌直达轮询（原实现丢弃该令牌）。</summary>
    public Task ExecuteAsync(Entity entity, CommandMetaComponent meta, CancellationToken cancellationToken)
        => ExecuteCoreAsync(entity, meta, cancellationToken);

    private async Task ExecuteCoreAsync(Entity entity, CommandMetaComponent meta, CancellationToken cancellationToken)
    {
        var probe = meta.Target;
        if (string.IsNullOrWhiteSpace(probe))
        {
            SetFailure(entity, "wait-until: 缺少探测函数名");
            return;
        }

        if (!TryParse(meta, probe, out var parameters, out var expectedContains, out var timeoutMs, out var intervalMs, out var outputTarget, out var failTokens, out var parseError))
        {
            SetFailure(entity, $"wait-until: {parseError}");
            return;
        }

        var scope = TerminationScope.Current;
        // 预算留尾：外层命令协调器会在 timeoutMs 到达时强制退出并覆盖本命令文案；
        // 先留一个轮询间隔的余量自行收尾，才能把「最后一次探针文本」带进失败证据。
        var selfBudgetMs = timeoutMs > 0 ? Math.Max(1, timeoutMs - Math.Max(intervalMs, 100)) : 0;
        var deadline = selfBudgetMs > 0 ? Environment.TickCount64 + selfBudgetMs : long.MaxValue;

        // 两枚令牌各自保留，不合并成一个观察面：合并后「本命令预算到点」与「作用域/宿主终止」不可区分，
        // 只会一律记成后者（29766ms≈30000-250 那次就是这样被写成"被外层取消"的）。
        // linked 只负责"任一即停"，归因用 cancelSource（1=预算先触发，2=作用域先触发，先到先记）。
        var budgetCt = cancellationToken;
        var scopeCt = scope?.Token ?? CancellationToken.None;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(budgetCt, scopeCt);
        var token = linked.Token;
        // 归因标志用堆上对象持有（供多线程回调 ref 写，避免捕获局部变量取 ref 的可移植性问题）。
        var cancelSource = new CancelSourceFlag();
        using var budgetReg = budgetCt.Register(() => Interlocked.CompareExchange(ref cancelSource.Value, 1, 0));
        using var scopeReg = scopeCt.Register(() => Interlocked.CompareExchange(ref cancelSource.Value, 2, 0));
        string? lastText = null;
        var matched = false;
        var failedByTerminal = false;
        string? frameworkFailure = null;

        while (true)
        {
            // 强制退出/外部取消：立即停止轮询（不等待探测返回）。
            if (token.IsCancellationRequested)
            {
                // 回调理论上已同步跑过；兜底仍按"本地预算"归因，不得默认冒充外部终止。
                if (cancelSource.Value == 0) cancelSource.Value = 1;
                break;
            }

            var remainingMs = deadline == long.MaxValue
                ? (long?)null
                : Math.Max(0, deadline - Environment.TickCount64);
            if (remainingMs is 0) break;

            try
            {
                // 探测本身必须有界：原语不接 ct，故以剩余 deadline 为窗口竞速；到点即放弃（不拖死命令）。
                var window = remainingMs is { } remain
                    ? TimeSpan.FromMilliseconds(remain)
                    : System.Threading.Timeout.InfiniteTimeSpan;
                // 预算穿透：探测调用的函数预算不得短于等待窗口（否则「外层 330s / 内层 30s」错配 →
                // 每 30s 空撞一次框架超时）。窗口无界（未声明 timeout）时沿用框架默认。
                var probeBudget = remainingMs is { } budget
                    ? (int)Math.Min(budget, int.MaxValue)
                    : (int?)null;
                var run = await BoundedRun.RunAsync(
                    _ => EventPlatformExecutor.InvokeAsync(probe, parameters, probeBudget),
                    window,
                    token).ConfigureAwait(false);

                if (run.Kind == BoundedRunOutcomeKind.TimedOut)
                {
                    lastText = $"探测 '{probe}' 超出等待窗口仍未返回";
                    break;
                }
                if (run.Kind == BoundedRunOutcomeKind.OuterCanceled)
                {
                    // 谁先触发由 cancelSource 归因，这里只停轮询。
                    if (cancelSource.Value == 0) cancelSource.Value = 1;
                    break;
                }

                var invocation = run.Value!;
                if (!invocation.PlatformAvailable || invocation.Result is null)
                {
                    // 目标执行面已消失（IEventPlatform 未注册/已释放）：重试不可能恢复 ⇒ 显式终止，禁空转到超时。
                    frameworkFailure = invocation.Error ?? "IEventPlatform 不可用（目标执行面已消失）";
                    break;
                }

                if (!invocation.Result.IsSuccess)
                {
                    lastText = invocation.Result.ErrorMessage;
                    // 框架级终态（超时/空闲挂起/信号丢失/框架异常/对账失败/已取消）重试无意义 ⇒ 立即失败，
                    // 不再「每 30s 撞一次、空转整段 timeout」。
                    if (IsTerminalFrameworkFailure(invocation.Result.Outcome))
                    {
                        frameworkFailure = lastText;
                        break;
                    }
                }
                else
                {
                    lastText = invocation.Result.Output?.ToString() ?? string.Empty;
                    matched = lastText.IndexOf(expectedContains, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch (Exception ex)
            {
                // 异常也带类型：仅 ex.Message 无法区分「目标未就绪（可重试）」与「调用链破裂（终态）」。
                lastText = $"{ex.GetType().Name}: {ex.Message}";

                if (token.IsCancellationRequested)
                {
                    if (cancelSource.Value == 0) cancelSource.Value = 1;
                    break;
                }

                // 目标会话/进程已消失（对象已释放 / 探测链路被取消）：重试不会恢复 ⇒ 显式终止，禁空转到超时。
                if (IsSubjectGone(ex))
                {
                    frameworkFailure = $"探测 '{probe}' 的目标会话/进程已消失: {ex.GetType().Name}: {ex.Message}";
                    break;
                }
            }

            // 终态短路：任务已进入失败终态（Faulted/Cancelled/Failed/Error）⇒ 立即失败，不白等到 timeout。
            if (!matched && MatchesFailure(lastText, failTokens))
            {
                failedByTerminal = true;
                break;
            }

            if (matched || Environment.TickCount64 >= deadline) break;

            var delay = intervalMs;
            if (deadline != long.MaxValue)
            {
                var left = deadline - Environment.TickCount64;
                delay = (int)Math.Max(0, Math.Min(delay, left));
            }
            if (delay <= 0) break;

            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cancelSource.Value == 0) cancelSource.Value = 1;
                break;
            }
        }

        if (matched)
        {
            if (_stateAccessor != null && !string.IsNullOrWhiteSpace(outputTarget))
                _stateAccessor.SetValue(outputTarget!, lastText);

            SetSuccess(entity, lastText);
            return;
        }

        var detail = string.IsNullOrWhiteSpace(lastText) ? "(空)" : LogTextTruncation.TruncateForLog(lastText);

        // 取消 ≠ 超时：按「谁先触发」如实归因，禁把本命令自己的预算到点冒充成外部终止。
        if (cancelSource.Value == 2)
        {
            // 作用域令牌先触发 = 真正的窗体关闭/宿主终止。
            SetFailure(entity, $"wait-until '{probe}' 被外部终止（宿主终止/窗体关闭），未产出结果；最后一次: '{detail}'");
            return;
        }

        if (cancelSource.Value == 1)
        {
            // 预算令牌先触发 = 本命令自己的超时：先落终态再请求强制退出（顺序不能反，
            // 否则 scope.Terminate 会把协调器当作 outer 的令牌先打掉，反被归类成「被外层取消」）。
            SetFailure(entity,
                $"wait-until '{probe}' 超时（{timeoutMs}ms）: 结果不含 '{expectedContains}' — 最后一次 '{detail}'");
            scope?.Terminate(TerminationReason.IdleHung,
                $"wait-until '{probe}' 未在 {timeoutMs}ms 内命中 '{expectedContains}'");
            return;
        }

        // 框架级终态：探测链路本身不可用（超时/空闲/信号丢失/框架异常/对账失败），重试无意义 ⇒ 立即失败。
        if (frameworkFailure is not null)
        {
            var reason = LogTextTruncation.TruncateForLog(frameworkFailure);
            SetFailure(entity,
                $"wait-until '{probe}' 探测失败（框架终态，不再空转）: {reason}");
            scope?.Terminate(TerminationReason.Failed, $"wait-until '{probe}' 探测失败（框架终态）: {reason}");
            return;
        }

        if (failedByTerminal)
        {
            SetFailure(entity,
                $"wait-until '{probe}' 终态失败（命中 failWhen）: '{detail}'");
            scope?.Terminate(TerminationReason.Failed,
                $"wait-until '{probe}' 命中终态失败（failWhen）");
            return;
        }

        // 超时 = 无进展终止：先落终态再请求强制退出（作用域存在时后续命令不再执行）。
        SetFailure(entity,
            $"wait-until '{probe}' 超时（{timeoutMs}ms）: 结果不含 '{expectedContains}' — 最后一次 '{detail}'");
        scope?.Terminate(TerminationReason.IdleHung,
            $"wait-until '{probe}' 未在 {timeoutMs}ms 内命中 '{expectedContains}'");
    }

    /// <summary>取消归因标志（1=命令预算先触发，2=作用域/宿主终止先触发）：供跨线程回调 ref 写。</summary>
    private sealed class CancelSourceFlag
    {
        public int Value;
    }

    /// <summary>目标已消失判据（结构类型判定，禁文本匹配）：对象已释放 / 探测链路自身被取消 ⇒ 重试无意义。</summary>
    public static bool IsSubjectGone(Exception ex)
        => ex is ObjectDisposedException or OperationCanceledException;

    /// <summary>框架级终态判据（纯函数）：该类失败重试无法恢复，等待应立即终止而非继续轮询。</summary>
    public static bool IsTerminalFrameworkFailure(InvocationOutcome outcome)
        => outcome is InvocationOutcome.FrameworkTimedOut
            or InvocationOutcome.FrameworkIdleHung
            or InvocationOutcome.FrameworkFault
            or InvocationOutcome.SignalLost
            or InvocationOutcome.ReconcileFault
            or InvocationOutcome.Cancelled;

    /// <summary>终态失败判据（纯函数，唯一判据内核）：探测文本命中任一失败词即真（空词表/空文本恒假）。</summary>
    public static bool MatchesFailure(string? text, IReadOnlyList<string> failTokens)
        => Criterion.AnyContains(text, failTokens);

    /// <summary>解析命令面：expectedContains/contains（条件）、timeout/interval/output（命令级），其余为探测函数参数。</summary>
    private static bool TryParse(
        CommandMetaComponent meta,
        string probe,
        out Dictionary<string, object?> parameters,
        out string expectedContains,
        out int timeoutMs,
        out int intervalMs,
        out string? outputTarget,
        out IReadOnlyList<string> failTokens,
        out string? error)
    {
        parameters = new Dictionary<string, object?>();
        expectedContains = string.Empty;
        timeoutMs = DefaultTimeoutMs;
        intervalMs = DefaultIntervalMs;
        outputTarget = null;
        failTokens = Array.Empty<string>();
        error = null;

        if (meta.Parameters != null)
        {
            foreach (var kvp in meta.Parameters)
                parameters[kvp.Key] = kvp.Value;
        }

        // 判据解析单源（ExpectationSpec）：别名优先级 + 命中键从入参移除（自身回显不参与恒真判据）。
        ExpectationSpec.TryResolve(parameters, ExpectationSpec.WaitUntilKeys, out expectedContains);
        if (ExpectationSpec.TryRejectEmpty(expectedContains, ExpectationSpec.WaitUntilKeys, out var expectationError))
        {
            error = expectationError;
            return false;
        }

        // 恒真判据守卫（结构事实）：期望词命中探针名/入参回显 ⇒ 0 轮必然命中，不是等待而是回显。
        if (ProbeEchoGuard.IsTautological(expectedContains, probe, parameters))
        {
            error = $"期望词 '{expectedContains}' 命中探针输入回显（恒真判据）：请改用 expectedStatus 指向结果状态词（如 active=false / Completed）";
            return false;
        }

        // 数值参数读取唯一实现（InvocationArgs 三态）：非法值显式失败，不再静默落默认。
        var timeout = InvocationArgs.Timeout(parameters, DefaultTimeoutMs);
        if (timeout.Error is not null)
        {
            error = timeout.Error;
            return false;
        }

        timeoutMs = timeout.BudgetMs ?? 0; // null = 显式 0（未声明 deadline，无限等待）
        parameters.Remove("timeout");

        var interval = InvocationArgs.Int(parameters, "interval");
        if (interval.Present)
        {
            if (!interval.Valid || interval.Value <= 0)
            {
                error = $"interval 必须是正整数：'{interval.Raw}'";
                return false;
            }

            intervalMs = interval.Value;
            parameters.Remove("interval");
        }

        if (InvocationArgs.Text(parameters, "output") is { } o)
        {
            outputTarget = o;
            parameters.Remove("output");
        }

        // failWhen/failContains：终态失败词表（逗号或竖线分隔）；命中即短路失败，不等到 timeout。
        var failKey = parameters.ContainsKey("failWhen") ? "failWhen"
            : parameters.ContainsKey("failContains") ? "failContains"
            : null;
        if (failKey is not null)
        {
            failTokens = InvocationArgs.Tokens(parameters, failKey);
            parameters.Remove(failKey);
        }

        return true;
    }
}
