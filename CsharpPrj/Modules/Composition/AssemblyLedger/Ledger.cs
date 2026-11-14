#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BasicMethod.Block;

namespace Modules.Composition.Assembly;

/// <summary>步骤登记口：计划行 → 账本条目的唯一写入面。</summary>
public interface IAssemblyStepSink
{
    void Add(string name, Func<CancellationToken, Task> execute, bool isFatal = true, Func<string?>? skipReason = null);
}

/// <summary>种类 → 执行体绑定：由调用方按种类给出，本层不内建任何领域种类。</summary>
public delegate void AssemblyStepBinder<TKind>(AssemblyStepDefinition<TKind> step, AssemblyLedgerBase sink);

/// <summary>
/// 计划 → 登记的唯一分派实现：按计划登记序逐行取绑定器注册，本层不含执行循环
/// （执行循环唯一来源是 <see cref="BlockPipeline"/>）。
/// </summary>
public static class AssemblyPlanRunner
{
    public static void Bind<TKind>(
        IReadOnlyList<AssemblyStepDefinition<TKind>> plan,
        IReadOnlyDictionary<TKind, AssemblyStepBinder<TKind>> binders,
        AssemblyLedgerBase sink)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(binders);
        ArgumentNullException.ThrowIfNull(sink);

        foreach (var step in plan)
        {
            if (!binders.TryGetValue(step.Kind, out var binder))
                throw new ArgumentOutOfRangeException(nameof(step), step.Kind, "未登记的装配步骤种类。");
            binder(step, sink);
        }
    }
}

/// <summary>
/// 装配账本：按登记顺序执行步骤，显式 <c>IsFatal</c>、跳过必须带原因、首个致命失败即停并点名。
/// <para>顺序 100% 来自登记序，本类不排序、不推导依赖。执行循环不在本类：步骤登记后被投影为块，
/// 唯一循环是 <see cref="BlockPipeline"/>；本类只保留「诊断 → 账本报告」的投影。</para>
/// <para>取消语义：步骤抛 <see cref="OperationCanceledException"/> 且本块 token 已取消 → 记 Aborted 并停止，
/// 报告 <see cref="AssemblyReport.Cancelled"/>=true；token 未取消的 OCE 记失败（带来源），不冒充取消。</para>
/// </summary>
public abstract class AssemblyLedgerBase : IAssemblyStepSink
{
    private sealed record Entry(
        string Name,
        Func<CancellationToken, Task> Execute,
        bool IsFatal,
        Func<string?>? SkipReason);

    /// <summary>取消口径（唯一文案）：任一步取消即整次装配记为 Aborted + cancelled。</summary>
    private const string AbortReason = "startup cancelled";

    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, bool> _fatalities = new(StringComparer.Ordinal);
    private readonly BlockPipeline _blocks;
    private readonly Func<long> _clockMilliseconds;
    private readonly string _name;

    private IReadOnlyList<AssemblyStageDeclaration> _manifest = Array.Empty<AssemblyStageDeclaration>();
    private IReadOnlyList<AssemblyStepReport> _stageSteps = Array.Empty<AssemblyStepReport>();

    protected AssemblyLedgerBase(string name, Func<long> clockMilliseconds)
    {
        _name = string.IsNullOrWhiteSpace(name) ? "startup" : name!;
        _clockMilliseconds = clockMilliseconds ?? throw new ArgumentNullException(nameof(clockMilliseconds));
        // 登记即入块：执行序 = 登记序，本类不再持第二份执行循环。
        _blocks = new BlockPipeline(_name);
    }

    /// <summary>步骤即将开始时的回调（宿主用于把步骤名写入可观测状态）。</summary>
    public Action<string>? OnStepStarting { get; set; }

    /// <summary>领域扩展槽（如数据根解析结果）：本层不解释其类型。</summary>
    public object? DomainPayload { get; private set; }

    public void AttachManifest(IReadOnlyList<AssemblyStageDeclaration> manifest)
        => _manifest = manifest ?? Array.Empty<AssemblyStageDeclaration>();

    public void AttachStageSteps(IReadOnlyList<AssemblyStepReport> stageSteps)
        => _stageSteps = stageSteps ?? Array.Empty<AssemblyStepReport>();

    public void AttachDomainPayload(object? payload) => DomainPayload = payload;

    /// <param name="name">步骤名（报告与失败归因的唯一键）。</param>
    /// <param name="execute">步骤体；抛异常即失败。</param>
    /// <param name="isFatal">失败是否阻断后续步骤。<b>必须逐条判断</b>：默认 true 只用于「后续步骤依赖它」的情况。</param>
    /// <param name="skipReason">返回非 null 表示跳过；返回值即跳过原因（空串视为编程错误）。</param>
    public AssemblyLedgerBase Add(
        string name,
        Func<CancellationToken, Task> execute,
        bool isFatal = true,
        Func<string?>? skipReason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(execute);

        foreach (var entry in _entries)
        {
            if (string.Equals(entry.Name, name, StringComparison.Ordinal))
                throw new InvalidOperationException($"重复的装配步骤名 '{name}'。");
        }

        var added = new Entry(name, execute, isFatal, skipReason);
        _entries.Add(added);
        _fatalities[name] = isFatal;
        _blocks.Add(new StepBlock(added, step => OnStepStarting?.Invoke(step)));
        return this;
    }

    public AssemblyLedgerBase Add(
        string name,
        Action<CancellationToken> execute,
        bool isFatal = true,
        Func<string?>? skipReason = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return Add(name, ct =>
        {
            execute(ct);
            return Task.CompletedTask;
        }, isFatal, skipReason);
    }

    void IAssemblyStepSink.Add(
        string name,
        Func<CancellationToken, Task> execute,
        bool isFatal,
        Func<string?>? skipReason)
        => Add(name, execute, isFatal, skipReason);

    /// <summary>执行并把结果投影为报告输入（时长 = 同一时钟进入/离开两点的读数之差）。</summary>
    protected async Task<AssemblyReportInputs> ExecuteAsync(CancellationToken cancellationToken)
    {
        long startedMs = _clockMilliseconds();

        // 宿主在 UI 线程上启动（D3D11 线程契约），续体必须回到同一线程：显式 opt-in 上下文保持，
        // 不使用内核默认的 ConfigureAwait(false)。
        var context = new BlockContext(cancellationToken) { PreserveCallerContext = true };
        var run = await _blocks.RunAsync(context, cancellationToken).ConfigureAwait(true);

        // 空跳过原因是编程错误：既有语义是直接从执行入口抛出（不落成失败行），这里按原异常重放。
        foreach (var diagnostic in run.Diagnostics)
        {
            if (diagnostic.Exception is EmptySkipReasonException programmingError)
                throw programmingError;
        }

        var steps = new List<AssemblyStepReport>(run.Diagnostics.Count);
        foreach (var diagnostic in run.Diagnostics)
        {
            var isFatal = _fatalities.TryGetValue(diagnostic.BlockName, out var declaredFatal) && declaredFatal;
            var durationMs = (long)diagnostic.Duration.TotalMilliseconds;
            steps.Add(diagnostic.Outcome switch
            {
                BlockOutcome.Success => AssemblyStepReport.Success(diagnostic.BlockName, durationMs, isFatal),
                BlockOutcome.Skipped => AssemblyStepReport.Skipped(
                    diagnostic.BlockName, diagnostic.Message ?? "跳过", durationMs, isFatal),
                // 取消口径沿用既有文案：报告消费方（状态行/轨迹）只认这一个说法。
                BlockOutcome.Aborted => AssemblyStepReport.Aborted(
                    diagnostic.BlockName, AbortReason, durationMs, isFatal),
                _ => AssemblyStepReport.Failed(
                    diagnostic.BlockName, diagnostic.Message ?? "装配步骤失败", durationMs, isFatal),
            });
        }

        return new AssemblyReportInputs(
            _name,
            steps,
            _stageSteps,
            _manifest,
            run.Outcome == BlockRunOutcome.Aborted,
            _clockMilliseconds() - startedMs);
    }

    /// <summary>账本条目 → 块：跳过 = <see cref="BlockResult.Skip"/>，致命性 = <see cref="BlockPolicy.IsFatal"/>，取消 = Aborted。</summary>
    private sealed class StepBlock : IBlock
    {
        private readonly Entry _entry;
        private readonly Action<string>? _onStepStarting;

        public StepBlock(Entry entry, Action<string>? onStepStarting)
        {
            _entry = entry;
            _onStepStarting = onStepStarting;
        }

        public string Name => _entry.Name;

        public string Description => $"startup step {_entry.Name}";

        /// <summary>
        /// 非本运行取消的 OCE：带出来源、内层链与首个堆栈帧，便于定位是哪个库/嵌套任务取消了。
        /// <para>这条文本进失败行（不吞），与「本运行已取消 → Aborted」是两种不同的事实。</para>
        /// </summary>
        private static string DescribeForeignCancellation(OperationCanceledException ex)
        {
            var source = string.IsNullOrEmpty(ex.Source) ? "unknown" : ex.Source;
            var inner = ex.InnerException is { } nested
                ? $" inner={nested.GetType().Name}: {OneLineText(nested.Message)}"
                : string.Empty;
            return $"OperationCanceledException 但本运行 token 未取消（source={source}{inner}，"
                   + $"位置={FirstFrame(ex)}）：{OneLineText(ex.Message)}";
        }

        private static string FirstFrame(Exception ex)
        {
            var stack = ex.StackTrace;
            if (string.IsNullOrEmpty(stack))
                return "无堆栈";

            var lineBreak = stack.IndexOf('\n');
            return (lineBreak < 0 ? stack : stack[..lineBreak]).Trim();
        }

        private static string OneLineText(string? text)
            => string.IsNullOrEmpty(text) ? string.Empty : text.Replace('\r', ' ').Replace('\n', ' ').Trim();

        /// <summary>只声明致命性：重试/超时/收敛一律保持默认（装配步骤不做内核级重跑）。</summary>
        public BlockPolicy Policy => new() { IsFatal = _entry.IsFatal };

        public async Task<BlockResult> ExecuteAsync(BlockContext context, CancellationToken cancellationToken = default)
        {
            var skipReason = _entry.SkipReason?.Invoke();
            if (skipReason is not null)
            {
                // 跳过必须说明理由：空串是编程错误，按既有语义抛出（由 ExecuteAsync 重放）。
                if (skipReason.Length == 0)
                    throw new EmptySkipReasonException(
                        $"装配步骤 '{_entry.Name}' 的跳过原因为空：跳过必须说明理由。");
                return BlockResult.Skip(skipReason);
            }

            _onStepStarting?.Invoke(_entry.Name);
            try
            {
                await _entry.Execute(cancellationToken).ConfigureAwait(true);
                return BlockResult.Ok();
            }
            catch (OperationCanceledException ex)
            {
                // 折叠判据看**本块 token 事实**，不看异常类型：只有本次运行真被取消才是 Abort。
                // 内层 OCE（库自带 CTS 超时、嵌套 Task 取消）与本次运行无关，若也折成 Abort，
                // 阶段死在中间却记成「已取消/正常收尾」——「取消」这个词就在账上失去意义。这种情况记失败并带来源。
                if (!cancellationToken.IsCancellationRequested)
                    return BlockResult.Fail(DescribeForeignCancellation(ex), ex);

                // 取消不是业务失败：记 Aborted 并停止，报告 cancelled=true（调用方走取消收口）。
                return BlockResult.Abort(AbortReason);
            }
            catch (Exception ex)
            {
                // 非致命失败已由内核记 Failed 并继续；致命失败由内核停止并点名。
                return BlockResult.Fail(ex.Message, ex);
            }
        }
    }

    /// <summary>空跳过原因（编程错误）的标记异常：内核会把它记成失败行，执行入口据此在原语义上重抛。</summary>
    private sealed class EmptySkipReasonException : InvalidOperationException
    {
        public EmptySkipReasonException(string message)
            : base(message)
        {
        }
    }
}

/// <summary>带报告类型的装配账本：报告由调用方经 <see cref="CreateReport"/> 给出实例。</summary>
public abstract class AssemblyLedger<TReport> : AssemblyLedgerBase
    where TReport : AssemblyReport
{
    protected AssemblyLedger(string name, Func<long> clockMilliseconds)
        : base(name, clockMilliseconds)
    {
    }

    public async Task<TReport> RunAsync(CancellationToken cancellationToken = default)
        => CreateReport(await ExecuteAsync(cancellationToken).ConfigureAwait(true));

    protected abstract TReport CreateReport(AssemblyReportInputs inputs);
}

/// <summary>入口钩子 → 步骤体的通用折算（缺钩子是接线错误，按失败记账并点名）。</summary>
public static class AssemblyHooks
{
    public static Func<CancellationToken, Task> Require<TCtx>(
        Func<TCtx, CancellationToken, Task>? hook,
        string stepName,
        TCtx context)
        => hook is null
            ? _ => throw new InvalidOperationException($"装配步骤 '{stepName}' 缺少入口钩子（入口未接线）。")
            : ct => hook(context, ct);

    public static Func<string?>? SkipReason<TCtx>(
        Func<TCtx, string?>? source,
        TCtx context)
        => source is null ? null : () => source(context);
}
