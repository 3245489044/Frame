namespace Modules.Frameworks.BaseContextKernel;

public sealed record RunTerminalContext(
    string TaskKey,
    string RunId,
    string? AgentDbPath = null,
    string? ControlPlaneDbPath = null,
    string? RepoRoot = null);

public sealed record RunTerminalStageResult(
    bool Ok,
    int Processed = 0,
    int Changed = 0,
    string? Note = null,
    IReadOnlyList<string>? Warnings = null);

public sealed record RunTerminalStageReport(
    string Stage,
    bool Ok,
    int Processed,
    int Changed,
    string? Note,
    string? Error,
    IReadOnlyList<string> Warnings);

public sealed record RunTerminalReport(
    string TaskKey,
    string RunId,
    IReadOnlyList<RunTerminalStageReport> Stages,
    IReadOnlyList<string> Warnings)
{
    public bool Ok => Stages.All(s => s.Ok);
    public IReadOnlyList<string> Errors => Stages.Where(s => !s.Ok && !string.IsNullOrWhiteSpace(s.Error))
        .Select(s => s.Stage + ":" + s.Error).ToArray();
}

/// <summary>运行终态物化阶段端口：投影同步 / 归一化资产 / 蒸馏 / 派生刷新等按名称注册。</summary>
public interface IRunTerminalStage
{
    string Name { get; }

    RunTerminalStageResult Execute(RunTerminalContext context);
}

/// <summary>
/// 运行终态通用管线：按注册顺序执行阶段，单阶段失败隔离并写入报告，不中断其他阶段，不静默吞错。
/// </summary>
public sealed class RunTerminalPipeline
{
    private readonly IReadOnlyList<IRunTerminalStage> _stages;

    public RunTerminalPipeline(IEnumerable<IRunTerminalStage>? stages = null)
    {
        _stages = stages?.Where(s => s is not null).ToArray() ?? Array.Empty<IRunTerminalStage>();
    }

    public RunTerminalReport Run(RunTerminalContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(context.TaskKey)) throw new ArgumentException("run-terminal-task-key-empty");
        var reports = new List<RunTerminalStageReport>();
        var warnings = new List<string>();
        foreach (var stage in _stages)
        {
            try
            {
                var result = stage.Execute(context) ?? new RunTerminalStageResult(false, Note: "stage-null-result");
                if (!result.Ok && string.IsNullOrWhiteSpace(result.Note))
                    warnings.Add(stage.Name + ":stage-failed");
                if (result.Warnings is not null)
                {
                    foreach (var warning in result.Warnings)
                        if (!string.IsNullOrWhiteSpace(warning)) warnings.Add(warning);
                }

                reports.Add(new RunTerminalStageReport(
                    stage.Name,
                    result.Ok,
                    result.Processed,
                    result.Changed,
                    result.Note,
                    result.Ok ? null : result.Note,
                    result.Warnings ?? Array.Empty<string>()));
            }
            catch (Exception ex)
            {
                var error = ex.GetType().Name + ":" + ex.Message;
                warnings.Add(stage.Name + ":exception:" + error);
                reports.Add(new RunTerminalStageReport(stage.Name, false, 0, 0, null, error, Array.Empty<string>()));
            }
        }

        return new RunTerminalReport(context.TaskKey, context.RunId, reports, warnings);
    }
}
