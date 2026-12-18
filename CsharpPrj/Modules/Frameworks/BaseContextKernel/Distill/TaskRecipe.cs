using System.Text.Json.Nodes;

namespace Modules.Frameworks.BaseContextKernel;

public sealed record RecipeStep(string Tool, string Kind = "tool", bool Verification = false);

/// <summary>
/// 基础任务配方：由实际运行事实确定性归纳的通用步骤/验证/产物骨架，可版本化复用。
/// </summary>
public sealed record TaskRecipe
{
    public required string RecipeId { get; init; }
    public int Version { get; init; } = 1;
    public string Kind { get; init; } = "generic";
    public IReadOnlyList<RecipeStep> Steps { get; init; } = Array.Empty<RecipeStep>();
    public IReadOnlyList<string> RequiredTools { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> VerificationSteps { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ExpectedArtifacts { get; init; } = Array.Empty<string>();

    public string ToJson()
    {
        var steps = new JsonArray();
        foreach (var step in Steps)
        {
            steps.Add(new JsonObject
            {
                ["tool"] = step.Tool,
                ["kind"] = step.Kind,
                ["verification"] = step.Verification,
            });
        }

        var root = new JsonObject
        {
            ["recipeId"] = RecipeId,
            ["version"] = Version,
            ["kind"] = Kind,
            ["steps"] = steps,
            ["requiredTools"] = new JsonArray(RequiredTools.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["verificationSteps"] = new JsonArray(VerificationSteps.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["expectedArtifacts"] = new JsonArray(ExpectedArtifacts.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
        };
        return root.ToJsonString();
    }

    /// <summary>结构摘要：忽略 version 等元数据，仅用于判断配方结构是否变化。</summary>
    public string StructureKey() => StructureKeyOf(ToJson());

    public static string StructureKeyOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return string.Empty;
        try
        {
            var root = JsonNode.Parse(json!) as JsonObject;
            if (root is null) return json!.Trim();
            root.Remove("version");
            root.Remove("stats");
            root.Remove("outcomeStats");
            return root.ToJsonString();
        }
        catch
        {
            return json!.Trim();
        }
    }
}

/// <summary>从规范化事实归纳通用任务配方：工具步骤/验证步骤/预期产物，结构稳定不随统计抖动。</summary>
public static class TaskRecipeBuilder
{
    public static TaskRecipe Build(RunDistillInput input, string? existingJson = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var recipeId = "generic:" + input.Scope.TaskFamily;
        var kind = "generic";
        var version = 1;
        var existing = JsonNode.Parse(string.IsNullOrWhiteSpace(existingJson) ? "{}" : existingJson!) as JsonObject;
        if (existing is not null)
        {
            var existingId = existing["recipeId"]?.ToString();
            if (!string.IsNullOrWhiteSpace(existingId)) recipeId = existingId!;
            var existingKind = existing["kind"]?.ToString();
            if (!string.IsNullOrWhiteSpace(existingKind)) kind = existingKind!;
            if (int.TryParse(existing["version"]?.ToString(), out var parsedVersion) && parsedVersion > 0)
                version = parsedVersion;
        }

        var steps = new List<RecipeStep>();
        var seenTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var evidence in input.Evidence.OrderBy(e => e.Seq))
        {
            if (string.IsNullOrWhiteSpace(evidence.Tool)) continue;
            if (!seenTools.Add(evidence.Tool!)) continue;
            steps.Add(new RecipeStep(evidence.Tool!, evidence.Kind.ToString().ToLowerInvariant(),
                evidence.Kind == RuntimeEvidenceKind.Verification));
        }

        var verificationSteps = new List<string>();
        foreach (var verification in input.Verifications)
        {
            var label = !string.IsNullOrWhiteSpace(verification.Kind) ? verification.Kind.Trim() : "verification";
            if (!verificationSteps.Contains(label, StringComparer.OrdinalIgnoreCase)) verificationSteps.Add(label);
        }
        foreach (var evidence in input.Evidence.Where(e => e.Kind == RuntimeEvidenceKind.Verification))
        {
            var label = !string.IsNullOrWhiteSpace(evidence.VerificationKind)
                ? evidence.VerificationKind!.Trim()
                : !string.IsNullOrWhiteSpace(evidence.Command) ? evidence.Command!.Trim() : "verification";
            if (!verificationSteps.Contains(label, StringComparer.OrdinalIgnoreCase)) verificationSteps.Add(label);
        }

        var artifacts = new List<string>();
        foreach (var evidence in input.Evidence.Where(e => e.Kind == RuntimeEvidenceKind.Artifact && !string.IsNullOrWhiteSpace(e.Path)))
        {
            if (!artifacts.Contains(evidence.Path!, StringComparer.OrdinalIgnoreCase)) artifacts.Add(evidence.Path!);
        }
        if (artifacts.Count == 0)
        {
            foreach (var file in input.Files.Where(f => f.Changed && !string.IsNullOrWhiteSpace(f.Path)))
            {
                if (!artifacts.Contains(file.Path, StringComparer.OrdinalIgnoreCase)) artifacts.Add(file.Path);
            }
        }

        var requiredTools = steps.Select(s => s.Tool).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var recipe = new TaskRecipe
        {
            RecipeId = recipeId,
            Version = version,
            Kind = kind,
            Steps = steps,
            RequiredTools = requiredTools,
            VerificationSteps = verificationSteps,
            ExpectedArtifacts = artifacts,
        };
        var changed = !string.Equals(TaskRecipe.StructureKeyOf(existingJson), recipe.StructureKey(), StringComparison.Ordinal);
        return changed ? recipe with { Version = version + (string.IsNullOrWhiteSpace(existingJson) ? 0 : 1) } : recipe;
    }
}
