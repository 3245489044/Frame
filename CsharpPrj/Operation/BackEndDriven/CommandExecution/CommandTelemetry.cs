using System.Diagnostics;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ContractFramework.Runtime;
using Modules.Threading;

namespace BackEndDriven.CommandExecution;

/// <summary>
/// 命令运行期遥测（S1·实时错误/慢-卡死报告）。
/// 解决“错误只在整条脚本结束才汇总、卡死的单条命令永不汇总”的实时盲区：
/// 在命令边界 begin/失败/超慢/卡死时**即时**出声，而不是结束才写 ExecutionResultMatrix。
/// 报告型（不打断执行、不触碰状态），健康/快速命令零开销（仅失败或超阈才 emit）。
/// </summary>
public interface ICommandTelemetry
{
    /// <summary>慢/卡死报告阈值等配置。</summary>
    CommandTelemetryOptions Options { get; }

    /// <summary>命令开始执行（低噪声进度；是否输出由 <see cref="CommandTelemetryOptions.BeginTrace"/> 控制）。</summary>
    void OnCommandBegin(int index, string rawCommand, string? action, string? target);

    /// <summary>命令失败（即时错误报告；异常可带完整堆栈供“详细错误”）。</summary>
    void OnCommandFailure(int index, string rawCommand, string? action, string? target, string error, long elapsedMs, Exception? exception = null);

    /// <summary>命令已运行超过慢阈值 / 疑似卡死（报告型；isHang=false 慢提示，true 升级为卡死）。</summary>
    void OnCommandSlowOrHang(int index, string rawCommand, string? action, string? target, long elapsedMs, bool isHang);
}

/// <summary>命令遥测阈值/开关（单一可配点；Slow 必须 &lt; Hang，两者 &gt;0 才启用对应报告）。</summary>
public sealed class CommandTelemetryOptions
{
    /// <summary>慢报告阈值：单条命令持续执行超过此仍未返回即报“慢/疑似卡死”提示。默认 15s。</summary>
    public TimeSpan SlowReport { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>卡死报告阈值：超过即升级为“卡死”报告（含 dump 建议）。默认对齐 <see cref="TimingDefaults.HangStall"/>（30s）。</summary>
    public TimeSpan HangReport { get; set; } = TimingDefaults.HangStall;

    /// <summary>是否打印每条命令 begin 进度行（默认关——健康路径保持静默，防刷屏）。</summary>
    public bool BeginTrace { get; set; }

    /// <summary>命令执行轨迹环容量（卡死时给出前序命令/脚本进度上下文）。默认 40。</summary>
    public int CommandTraceCapacity { get; set; } = 40;
}

/// <summary>
/// 默认控制台遥测实现：实时行写 <see cref="Console.Out"/>（FileDriven GUI/管道下被重定向到命名管道→终端），
/// 并以结构化消息写 <see cref="BackEndDriven.Diagnostics.BackEndLog"/> 持久化。
/// </summary>
public sealed class ConsoleCommandTelemetry : ICommandTelemetry
{
    private readonly CommandTelemetryOptions _options;
    private readonly RingBuffer<string> _commandTrace;
    private readonly HangEvidenceAssembler _assembler;

    /// <param name="options">慢/卡死阈值与追踪开关（缺省默认）。</param>
    /// <param name="evidenceSources">可选的资源侧取证源（db/ui/outbox 等），卡死取证瞬间经 <see cref="HangEvidenceAssembler"/> 统一装配进证据包；可空。</param>
    public ConsoleCommandTelemetry(CommandTelemetryOptions? options = null, IEnumerable<IHangEvidenceSource>? evidenceSources = null)
    {
        options ??= new CommandTelemetryOptions();
        _options = options;
        _commandTrace = new RingBuffer<string>(options.CommandTraceCapacity);
        IReadOnlyList<IHangEvidenceSource>? sources = null;
        if (evidenceSources is not null)
            sources = new List<IHangEvidenceSource>(evidenceSources);
        _assembler = new HangEvidenceAssembler(_commandTrace, sources);
    }

    public CommandTelemetryOptions Options => _options;

    /// <summary>
    /// 控制台旁路输出的**唯一写点**（Sink 单源）：实时遥测在 GUI 下经重定向管道直达终端，
    /// 因此保留 stdout 形态；但所有行必须经此方法，禁止在其它位置再直接写 <see cref="Console.Out"/>。
    /// <para>结构化事实仍由 <see cref="Diagnostics.BackEndLog"/> 的已声明键承载；
    /// 本方法只负责「人读的即时回显」，不承担级别/折叠/归档语义（那些走日志门面）。</para>
    /// </summary>
    private static void Echo(string line) => Console.WriteLine(line);

    public void OnCommandBegin(int index, string rawCommand, string? action, string? target)
    {
        // 轨迹环常开（容量有界）：诊断开关只控制"是否打印"，不再控制"是否记录"。
        // 2026-11-30 判卡时命令轨迹为 0 条，正是旧实现把记录也一起关掉所致。
        _commandTrace.Add($"[#{index}] {rawCommand}");
        if (_options.BeginTrace) Echo($"[cmd #{index}] {rawCommand}");
    }

    public void OnCommandFailure(int index, string rawCommand, string? action, string? target, string error, long elapsedMs, Exception? exception = null)
    {
        // 轨迹已由 OnCommandBegin 写入，避免同一命令在环内出现两条。
        Echo($"[运行错误] 命令 #{index} 执行失败({elapsedMs}ms): {rawCommand}");
        Echo($"           原因: {error}");
        if (exception != null)
            Echo($"           异常: {exception}");
        Diagnostics.BackEndLog.Log("CommandCoordinator_realtime_failure",
            new { index, rawCommand, action, target, error, elapsedMs });
    }

    public void OnCommandSlowOrHang(int index, string rawCommand, string? action, string? target, long elapsedMs, bool isHang)
    {
        var seconds = elapsedMs / 1000.0;
        // P8：慢/卡死不再"只报告不裁决"——观测同时经 JudgmentHub 入账（F/⊥ 由 FailureBudgetJudgmentSink 映射为
        // 失败预算，达 level=3 置 halt）。15s 为「尚不可判定」（命令可能只是慢），30s 为「有证据的卡死」。
        var counts = JudgmentCounts.Of(
            ("elapsedMs", (int)Math.Min(int.MaxValue, elapsedMs)),
            ("slowThresholdMs", (int)_options.SlowReport.TotalMilliseconds),
            ("hangThresholdMs", (int)_options.HangReport.TotalMilliseconds));
        if (isHang)
        {
            Echo($"[运行期诊断·卡死] 命令 #{index} 已停滞 {seconds:0.#}s 仍未返回: {rawCommand}");
            // 判卡取证单一归口：经 HangEvidenceAssembler 装配（执行轨迹环 + 注入资源探针）→ 再渲染进程证据块。
            var evidence = _assembler.Assemble(
                probe: null,
                stallMilliseconds: elapsedMs,
                verdict: HangVerdict.ConfirmedHang,
                runKey: action,
                step: rawCommand);
            PrintEvidenceBlock(index, target, elapsedMs, evidence);
            Diagnostics.BackEndLog.Log("CommandCoordinator_realtime_hang",
                new { index, rawCommand, action, target, elapsedMs });
            JudgmentHub.Publish(JudgmentFact.Fail("command", $"#{index}", "command-hang",
                $"命令停滞 {seconds:0.#}s 未返回（action={action} target={target}）：{rawCommand}", counts));
        }
        else
        {
            Echo($"[运行期诊断] 命令 #{index} 已执行 {seconds:0.#}s 仍未返回(疑似慢/卡死): {rawCommand}");
            Echo($"            action={action} target={target}");
            Diagnostics.BackEndLog.Log("CommandCoordinator_realtime_slow",
                new { index, rawCommand, action, target, elapsedMs });
            JudgmentHub.Publish(JudgmentFact.Pending("command", $"#{index}", "command-slow",
                $"命令执行 {seconds:0.#}s 未返回，尚未达卡死阈值（action={action} target={target}）：{rawCommand}", counts));
        }
    }

    /// <summary>卡死时打印进程证据块：被卡命令轨迹 + 资源探针快照 + 进程/线程/线程池/内存快照（不落 dump 文件）。</summary>
    private void PrintEvidenceBlock(int index, string? target, long elapsedMs, HangEvidence evidence)
    {
        var pid = Environment.ProcessId;
        try
        {
            Echo("  ── 进程证据 ─────────────────────────────");

            // 命令执行轨迹尾（前序命令 → 被卡命令），反映脚本推进到哪（由装配器统一快照）
            var trace = evidence.RecentLogs;
            Echo($"  命令轨迹(最近 {trace.Count} 条, 末位≈被卡命令):");
            foreach (var line in trace)
                Echo($"    {line}");

            // 注入的资源侧探针快照（db/ui/outbox 等，取证瞬间抓取；可空）
            if (evidence.Context.Count > 0)
            {
                Echo("  资源探针快照:");
                foreach (var kv in evidence.Context)
                    Echo($"    {kv.Key}: {FormatEvidenceValue(kv.Value)}");
            }

            // 进程/线程/线程池/内存快照（廉价，不需跨线程取托管栈）
            using var proc = Process.GetCurrentProcess();
            ThreadPool.GetAvailableThreads(out int availW, out int availIo);
            ThreadPool.GetMaxThreads(out int maxW, out int maxIo);
            Echo($"  process: pid={pid} threads={proc.Threads.Count} workingSetMB={proc.WorkingSet64 / (1024 * 1024)}");
            Echo($"  threadpool: workerBusy={maxW - availW}/{maxW} iocpBusy={maxIo - availIo}/{maxIo} pending={ThreadPool.PendingWorkItemCount} completed={ThreadPool.CompletedWorkItemCount}");
            Echo($"  gc: heapMB={GC.GetTotalMemory(false) / (1024 * 1024)}  command=#{index} target={target} elapsedMs={elapsedMs}");

            // 锁归属诊断仅停留内存/控制台，不落任何 dump 文件到磁盘（遵守"debug 不往硬盘写文件"约定）。
            // 写锁长持的 owner 定位走进程内自报告（Agent OutboxWriter_flush_slow / NodeExecutionService 读源打点），无需离线 dump。
        }
        catch (Exception ex)
        {
            Echo($"  (进程证据采集失败: {ex.Message})");
        }
        Echo("  ───────────────────────────────────────────");
    }

    /// <summary>
    /// 证据值唯一渲染：集合展开为可读键值/元素，而不是 <c>ToString()</c> 得到类型名。
    /// 旧实现把 <c>List&lt;object&gt;</c> 打印成 "System.Collections.Generic.List`1[System.Object]"，
    /// 判卡现场等于没有取证（2026-11-30 卡死块实证）。
    /// </summary>
    private static string FormatEvidenceValue(object? value)
    {
        switch (value)
        {
            case null:
                return "-";
            case string text:
                return text;
            case IEnumerable<KeyValuePair<string, object?>> map:
                return string.Join("; ", map.Select(pair => $"{pair.Key}={FormatEvidenceValue(pair.Value)}"));
            case System.Collections.IEnumerable items:
                var rendered = items.Cast<object?>()
                    .Take(16)
                    .Select(FormatEvidenceValue)
                    .ToArray();
                var suffix = items.Cast<object?>().Skip(16).Any() ? ", …" : string.Empty;
                return string.Join(", ", rendered) + suffix;
            default:
                return value.ToString() ?? "-";
        }
    }
}
