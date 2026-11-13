#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Modules.Composition.Assembly;

/// <summary>一次装配账本的投影输入（计划序步骤 + 阶段子表 + 清单 + 取消 + 装配体时长）。</summary>
public sealed record AssemblyReportInputs(
    string Name,
    IReadOnlyList<AssemblyStepReport> Steps,
    IReadOnlyList<AssemblyStepReport> StageSteps,
    IReadOnlyList<AssemblyStageDeclaration> Manifest,
    bool Cancelled,
    long ElapsedMilliseconds);

/// <summary>
/// 一次装配的报告（一等输出）：哪些步骤跑了、各多久、哪步跳了（带原因）、哪步致命。
/// <para>本类只承载与领域无关的账目与渲染骨架；文案前缀、状态标签、
/// 以及领域附加段（如数据根）由调用方经构造参数与两个扩展点给出。</para>
/// </summary>
public class AssemblyReport
{
    private readonly string _dumpPrefix;
    private readonly string _statusLabel;

    protected AssemblyReport(AssemblyReportInputs inputs, string dumpPrefix, string statusLabel)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        Name = inputs.Name;
        Steps = inputs.Steps ?? Array.Empty<AssemblyStepReport>();
        StageSteps = inputs.StageSteps ?? Array.Empty<AssemblyStepReport>();
        Manifest = inputs.Manifest ?? Array.Empty<AssemblyStageDeclaration>();
        Cancelled = inputs.Cancelled;
        ElapsedMilliseconds = inputs.ElapsedMilliseconds;
        _dumpPrefix = dumpPrefix ?? string.Empty;
        _statusLabel = statusLabel ?? string.Empty;
    }

    public string Name { get; }

    /// <summary>装配账本（顺序即执行顺序）。</summary>
    public IReadOnlyList<AssemblyStepReport> Steps { get; }

    /// <summary>折叠在单行步骤内的阶段子表。</summary>
    public IReadOnlyList<AssemblyStepReport> StageSteps { get; }

    /// <summary>阶段清单（含未启用及原因）。</summary>
    public IReadOnlyList<AssemblyStageDeclaration> Manifest { get; }

    public bool Cancelled { get; }

    /// <summary>装配体内部时长（进入执行 → 报告返回）；不是进程启动 total。</summary>
    public long ElapsedMilliseconds { get; }

    public bool HasFatalFailure
        => Steps.Any(s => s.IsFatalFailure) || StageSteps.Any(s => s.IsFatalFailure);

    /// <summary>成功 = 未取消且无致命失败；非致命失败不影响成立。</summary>
    public bool Succeeded => !Cancelled && !HasFatalFailure;

    public AssemblyStepReport? FirstFailure
        => Steps.FirstOrDefault(s => s.IsFailure) ?? StageSteps.FirstOrDefault(s => s.IsFailure);

    public int SuccessCount => Steps.Count(s => s.Outcome == AssemblyStepOutcome.Success);

    public int SkippedCount => Steps.Count(s => s.Outcome == AssemblyStepOutcome.Skipped)
                               + StageSteps.Count(s => s.Outcome == AssemblyStepOutcome.Skipped);

    public int FailedCount => Steps.Count(s => s.IsFailure) + StageSteps.Count(s => s.IsFailure);

    public int FatalFailureCount
        => Steps.Count(s => s.IsFatalFailure) + StageSteps.Count(s => s.IsFatalFailure);

    /// <summary>状态行追加的单行渲染段（无换行；前缀与领域附加段由调用方给出）。</summary>
    public string ToStatusSegment()
    {
        var suffix = DescribeStatusSuffix();
        var segment = $"{_statusLabel}=ok:{SuccessCount}"
                      + $" skip:{SkippedCount} fail:{FailedCount} fatal:{FatalFailureCount}"
                      + $" assemblyMs:{ElapsedMilliseconds} firstFailure:{FirstFailure?.Name ?? "none"}";
        return suffix.Length == 0 ? segment : segment + " " + suffix;
    }

    /// <summary>
    /// 一条命令可 dump 的完整报告（成功/失败同一入口）：逐步骤、阶段子表、阶段清单、领域附加段、
    /// 首个失败（步骤 + 错误 + 前序已跑步骤清单）。
    /// </summary>
    public string ToDump()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{_dumpPrefix} name={Name} succeeded={(Succeeded ? "true" : "false")}"
                      + $" cancelled={(Cancelled ? "true" : "false")} assemblyMs={ElapsedMilliseconds}"
                      + $" steps={Steps.Count} stages={StageSteps.Count}"
                      + $" skip={SkippedCount} failed={FailedCount} fatal={FatalFailureCount}");
        AppendHeaderLines(sb);

        sb.AppendLine("steps:");
        for (var i = 0; i < Steps.Count; i++)
            sb.AppendLine(Steps[i].ToRow(i + 1));

        if (StageSteps.Count > 0)
        {
            sb.AppendLine("stage-steps:");
            foreach (var stage in StageSteps)
                sb.AppendLine("  " + stage.ToRow(0).TrimStart());
        }

        if (Manifest.Count > 0)
        {
            sb.AppendLine("manifest:");
            foreach (var declaration in Manifest)
                sb.AppendLine(declaration.ToRow());
        }

        AppendDetailLines(sb);

        if (FirstFailure is { } failure)
        {
            var ranBefore = Steps
                .TakeWhile(s => !ReferenceEquals(s, failure))
                .Where(s => s.Outcome is AssemblyStepOutcome.Success
                            or AssemblyStepOutcome.Skipped)
                .Select(s => s.Name);
            sb.AppendLine($"first-failure: step={failure.Name} fatal={(failure.IsFatal ? "true" : "false")}"
                          + $" error=\"{failure.Error ?? "unknown"}\"");
            sb.AppendLine("ran-before: " + string.Join(",", ranBefore));
        }
        else
        {
            sb.AppendLine("first-failure: none");
        }

        return sb.ToString();
    }

    /// <summary>状态行尾部的领域附加段（无则返回空串，不追加分隔空格）。</summary>
    protected virtual string DescribeStatusSuffix() => string.Empty;

    /// <summary>dump 头部之后的领域附加行（如启动合计读数）。</summary>
    protected virtual void AppendHeaderLines(StringBuilder sb)
    {
    }

    /// <summary>dump 清单之后的领域附加段（如数据根解析结果）。</summary>
    protected virtual void AppendDetailLines(StringBuilder sb)
    {
    }
}
