using ContractFramework.Diagnostics;

namespace Common.Diagnostics;

/// <summary>
/// 结构化诊断的**唯一落盘实现**：一条 <see cref="DiagnosticReport"/> → 一条 <see cref="LogEntry"/>。
/// <para>三件事在这里闭合：① MsgId/Level/CollapseKey 一次写全（不再只有二元 category+message）；
/// ② 字段以 <c>f.&lt;key&gt;</c> 结构化入档（判据可复算，不靠正则拆正文）；
/// ③ 窗口抑制经 <see cref="LogEmissionGate"/>，被抑制条数回填 <c>f.suppressed</c>（首见一条 + 计数，不静默丢）。</para>
/// <para>不新增去重窗口：默认 100ms 去重仍由 <see cref="LogRepository"/> 承担；需要更长节拍的站点
/// 显式给 <see cref="DiagnosticReport.WindowMs"/>，避免全局改窗口改变既有判据的可见性。</para>
/// </summary>
public sealed class DiagnosticReportLogSink : IDiagnosticSink
{
    /// <summary>进程级单例（无状态，可安全共享）。</summary>
    public static DiagnosticReportLogSink Instance { get; } = new();

    /// <inheritdoc />
    public void Publish(in DiagnosticReport report) => Emit(report);

    /// <summary>落盘一条上报（形状不合格 ⇒ 抛；窗口内抑制 ⇒ 不落盘但不丢计数）。</summary>
    public static void Emit(in DiagnosticReport report)
    {
        report.Validate();

        var windowKey = report.WindowKey;
        if (report.WindowMs > 0 && !LogEmissionGate.ShouldEmit(windowKey, report.WindowMs))
        {
            return;
        }

        var entry = LoggingSetup.EntryFactory.CreateEntry(
            report.Severity.ToLogLevel(),
            LogCategory.System,
            report.Module,
            report.Message,
            report.Exception,
            callerFile: null,
            callerLine: 0,
            callerMember: null);
        entry.CategoryString = nameof(LogCategory.System);
        entry.Extensions["MsgId"] = report.MsgId;
        if (!string.IsNullOrWhiteSpace(report.CollapseKey))
        {
            // 只落显式折叠键：Info/Warning 的默认逐条语义保持不变（隐式折叠会掩盖不同结局）。
            entry.Extensions["CollapseKey"] = report.CollapseKey;
        }

        if (report.Fields is { Count: > 0 })
        {
            // 键序固定：同一条上报的归档/对比不受字典插入序影响。
            foreach (var key in report.Fields.Keys.OrderBy(static k => k, StringComparer.Ordinal))
            {
                entry.Extensions["f." + key] = report.Fields[key];
            }
        }

        if (report.WindowMs > 0)
        {
            var suppressed = LogEmissionGate.ConsumeSuppressed(windowKey);
            if (suppressed > 0)
            {
                // 窗口内被折叠的真实条数随首条一并可见（"没有发生"与"发生了但被折叠"可区分）。
                entry.Extensions["f.suppressed"] = suppressed;
            }
        }

        LogRepository.Write(entry);
    }
}
