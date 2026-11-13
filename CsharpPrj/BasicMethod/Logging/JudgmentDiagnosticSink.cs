using ContractFramework.Abstractions;
using ContractFramework.Diagnostics;
using ContractFramework.Runtime;

namespace Common.Diagnostics;

/// <summary>
/// 判据 → 结构化诊断的桥：把 <see cref="JudgmentFact"/> 投影为 <see cref="DiagnosticReport"/>，
/// 保证「裁决一定可见」（axis/subject/三值/适用性/受控码/计数全部作为结构化字段落档）。
/// <para>只做投影，不做处置：入账/halt 由 <see cref="IJudgmentSink"/> 的其他实现承担（框架不混领域语义）。</para>
/// </summary>
public sealed class JudgmentDiagnosticSink : IJudgmentSink
{
    private readonly IDiagnosticSink _diagnostics;

    /// <summary>默认接到 <see cref="DiagnosticReportLogSink"/>（日志门面）。</summary>
    public static JudgmentDiagnosticSink Instance { get; } = new(DiagnosticReportLogSink.Instance);

    /// <param name="diagnostics">下游诊断端口（通常为 <see cref="DiagnosticReportLogSink"/>）。</param>
    public JudgmentDiagnosticSink(IDiagnosticSink diagnostics)
        => _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));

    /// <inheritdoc />
    public void Publish(JudgmentFact fact)
    {
        if (fact is null) return;

        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["axis"] = fact.Axis,
            ["subject"] = fact.Subject,
            ["verdict"] = fact.Verdict.ToString(),
            ["applicable"] = fact.Applicability.ToString(),
            ["code"] = fact.Code.ToString(),
            ["counts"] = fact.Counts.Describe(),
            ["released"] = fact.Released,
        };
        if (!string.IsNullOrWhiteSpace(fact.Detail))
        {
            fields["detail"] = fact.Detail;
        }

        var report = new DiagnosticReport(
            msgId: "judgment." + fact.Axis + "." + (fact.Code.IsEmpty ? "none" : fact.Code.Value),
            severity: SeverityOf(fact.Verdict),
            module: "Judgment",
            message: fact.Describe(),
            // 同主体同码在窗口内折叠：裁决的事实是"状态"，不是每次调用的流水。
            collapseKey: fact.Axis + "|" + fact.Subject + "|" + fact.Code,
            fields: fields,
            windowMs: 5000);
        _diagnostics.Publish(report);
    }

    private static DiagnosticSeverity SeverityOf(ContractVerdict verdict) => verdict switch
    {
        ContractVerdict.False => DiagnosticSeverity.Error,
        ContractVerdict.Bottom => DiagnosticSeverity.Warning,
        _ => DiagnosticSeverity.Info,
    };
}
