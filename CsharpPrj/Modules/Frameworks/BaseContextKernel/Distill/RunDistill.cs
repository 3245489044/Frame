using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>运行后蒸馏输入（通用事实面：与具体业务领域无关）。</summary>
public sealed record RunDistillInput
{
    public required string TaskKey { get; init; }
    public required string RunId { get; init; }
    public required BaseScopeKey Scope { get; init; }
    public RunStatus Status { get; init; } = RunStatus.Succeeded;
    public RunUsage Usage { get; init; } = RunUsage.Zero;
    public int Steps { get; init; }
    public IReadOnlyList<RunFileFact> Files { get; init; } = Array.Empty<RunFileFact>();
    public IReadOnlyList<RunVerificationFact> Verifications { get; init; } = Array.Empty<RunVerificationFact>();
    public IReadOnlyList<string> Findings { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> OpenQuestions { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public string? OutputSummary { get; init; }
    public IReadOnlyList<RuntimeEvidence> Evidence { get; init; } = Array.Empty<RuntimeEvidence>();

    /// <summary>可选价值评估端口：条目置信分只来自 LLM ValueAssessment（返回 null/未注入写 0 未判定）。</summary>
    public Func<AssetValueFacts, ValueAssessment?>? ValueAssessor { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(TaskKey)) throw new ArgumentException("run-distill-task-key-empty");
        if (string.IsNullOrWhiteSpace(RunId)) throw new ArgumentException("run-distill-run-id-empty");
        ArgumentNullException.ThrowIfNull(Scope);
        if (Steps < 0) throw new ArgumentOutOfRangeException(nameof(Steps));
    }
}

public sealed record RunFileFact(string Path, string ContentDigest, bool Changed, string? OutlineSummary = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Path)) throw new ArgumentException("run-file-path-empty");
        if (string.IsNullOrWhiteSpace(ContentDigest)) throw new ArgumentException("run-file-digest-empty:" + Path);
    }
}

public sealed record RunVerificationFact(string Kind, bool Passed, string Evidence)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Kind)) throw new ArgumentException("run-verification-kind-empty");
    }
}

/// <summary>业务蒸馏器端口：业务模块只负责把运行事实提炼为业务条目，框架负责统一校验、作用域与写入。</summary>
public interface IBusinessContextExtractor
{
    string Name { get; }

    /// <summary>从通用运行事实提取业务级基础历史条目/任务配方建议（纯计算或可注入自身端口）。</summary>
    RunDistillResult Extract(RunDistillInput input);
}

public sealed record RunDistillResult
{
    public static RunDistillResult Empty { get; } = new(Array.Empty<BaseHistoryEntry>(), null, null, Array.Empty<string>());

    public RunDistillResult(
        IReadOnlyList<BaseHistoryEntry> historyEntries,
        string? genericRecipeJson = null,
        string? businessRecipeJson = null,
        IReadOnlyList<string>? warnings = null)
    {
        HistoryEntries = historyEntries ?? Array.Empty<BaseHistoryEntry>();
        GenericRecipeJson = genericRecipeJson;
        BusinessRecipeJson = businessRecipeJson;
        Warnings = warnings ?? Array.Empty<string>();
    }

    public IReadOnlyList<BaseHistoryEntry> HistoryEntries { get; }
    public string? GenericRecipeJson { get; }
    public string? BusinessRecipeJson { get; }
    public IReadOnlyList<string> Warnings { get; }
}

/// <summary>
/// 通用-业务蒸馏编排：先跑框架通用蒸馏（可由宿主以委托提供），再按注册顺序跑业务提取器；
/// 统一做作用域校验、来源补全与去重。业务插件不得扩大输出作用域。
/// </summary>
public sealed class RunDistillPipeline
{
    private readonly IReadOnlyList<IBusinessContextExtractor> _extractors;
    private readonly Func<RunDistillInput, RunDistillResult>? _genericDistiller;
    private readonly bool _validateEntries;

    public RunDistillPipeline(
        IEnumerable<IBusinessContextExtractor>? extractors = null,
        Func<RunDistillInput, RunDistillResult>? genericDistiller = null,
        bool validateEntries = true)
    {
        _extractors = extractors?.ToArray() ?? Array.Empty<IBusinessContextExtractor>();
        _genericDistiller = genericDistiller;
        _validateEntries = validateEntries;
    }

    public RunDistillResult Distill(RunDistillInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.Validate();
        var entries = new List<BaseHistoryEntry>();
        var warnings = new List<string>();
        string? genericRecipe = null;
        string? businessRecipe = null;

        if (_genericDistiller is not null)
        {
            Collect("generic", _genericDistiller(input), entries, warnings, ref genericRecipe, ref businessRecipe);
        }

        foreach (var extractor in _extractors)
        {
            try
            {
                var result = extractor.Extract(input);
                if (result is null)
                {
                    warnings.Add("extractor-null-result:" + extractor.Name);
                    continue;
                }

                Collect(extractor.Name, result, entries, warnings, ref genericRecipe, ref businessRecipe);
            }
            catch (Exception ex)
            {
                warnings.Add("extractor-exception:" + extractor.Name + ":" + ex.GetType().Name + ":" + ex.Message);
            }
        }

        // 统一校验作用域与来源；生产写库路径由 FinishRunWorkflow 对全量历史只做一次 Merge。
        if (_validateEntries)
        {
            var prepared = BaseHistoryMerge.ValidateEntries(entries, input.Scope, input.TaskKey, input.RunId);
            warnings.AddRange(prepared.Warnings);
            return new RunDistillResult(prepared.Accepted, genericRecipe, businessRecipe, warnings);
        }
        return new RunDistillResult(entries, genericRecipe, businessRecipe, warnings);
    }

    private static void Collect(
        string source,
        RunDistillResult result,
        List<BaseHistoryEntry> entries,
        List<string> warnings,
        ref string? genericRecipe,
        ref string? businessRecipe)
    {
        foreach (var warning in result.Warnings)
        {
            warnings.Add("distill:" + source + ":" + warning);
        }

        foreach (var entry in result.HistoryEntries)
        {
            if (entry is null)
            {
                warnings.Add("distill:null-entry:" + source);
                continue;
            }

            entries.Add(entry);
        }

        if (!string.IsNullOrWhiteSpace(result.GenericRecipeJson)) genericRecipe = result.GenericRecipeJson;
        if (!string.IsNullOrWhiteSpace(result.BusinessRecipeJson)) businessRecipe = result.BusinessRecipeJson;
    }
}
