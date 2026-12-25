using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace ValidationFramework.Checking;

public enum CheckScope
{
    Run = 0,
    Population = 1,
    Query = 2,
}

public sealed class CheckObservation
{
    public int Eligible { get; set; }
    public int Violating { get; set; }
    public object? Evidence { get; set; }
    public List<object?> Examples { get; set; } = new();
    public double? ObservedRate { get; set; }
}

public sealed class CheckDefinition<TItem, TProbe>
    where TProbe : class
{
    public string Id { get; init; } = string.Empty;
    public string Profile { get; init; } = "default";
    public string Surface { get; init; } = string.Empty;
    public string Severity { get; init; } = "low";
    public CheckScope Scope { get; init; } = CheckScope.Run;
    public bool Framework { get; init; } = true;
    public int MinEligible { get; init; } = 1;
    public string Description { get; init; } = string.Empty;
    public string Acceptance { get; init; } = string.Empty;
    public Func<TItem, bool>? Applies { get; init; }
    public Func<TItem, Dictionary<string, object?>?>? Test { get; init; }
    public Func<IReadOnlyList<TItem>, CheckObservation>? PopulationTest { get; init; }
    public Func<TProbe, CheckObservation>? QueryTest { get; init; }
}

public sealed class CheckResult<TItem, TProbe>
    where TProbe : class
{
    public CheckDefinition<TItem, TProbe> Definition { get; init; } = new();
    public int Eligible { get; init; }
    public int Violating { get; init; }
    public double? Rate { get; init; }
    public string Status { get; init; } = "clean";
    public object? Evidence { get; init; } = new Dictionary<string, object?>();
    public List<object?> Examples { get; init; } = new();
    public List<string> EvaluatedKeys { get; init; } = new();
    public List<string> ViolatingKeys { get; init; } = new();
    public JsonObject? Finding { get; init; }
}

public sealed class CheckEvaluation<TItem, TProbe>
    where TProbe : class
{
    public List<CheckResult<TItem, TProbe>> Checks { get; } = new();
    public List<JsonObject> Findings { get; } = new();
    public List<JsonObject> Surfaces { get; } = new();
    public JsonObject Summary { get; } = new();
    internal CheckEngineOptions Options { get; set; } = new();

    public JsonObject ToBaselineSnapshot(JsonObject window)
    {
        var checks = new JsonObject();
        foreach (var result in Checks)
        {
            checks[result.Definition.Id] = new JsonObject
            {
                ["surface"] = result.Definition.Surface,
                ["severity"] = result.Definition.Severity,
                ["status"] = result.Status,
                ["eligible"] = result.Eligible,
                ["violating"] = result.Violating,
                ["rate"] = result.Rate is null ? null : JsonValue.Create(result.Rate.Value),
            };
        }

        var findings = new JsonObject();
        foreach (var finding in Findings)
        {
            var id = CheckJson.GetString(finding, "id", string.Empty) ?? string.Empty;
            findings[id] = new JsonObject
            {
                ["severity"] = CheckJson.GetString(finding, "severity", "low"),
                ["occurrences"] = CheckJson.GetInt(finding, "occurrences", 0),
                ["eligible"] = CheckJson.GetInt(finding, "eligible", 0),
                ["violationRate"] = CheckJson.Property(finding, "violationRate")?.DeepClone(),
            };
        }

        return new JsonObject
        {
            ["schema"] = Options.BaselineSchema,
            ["generatedAtUtc"] = Options.UtcNow(),
            ["window"] = window.DeepClone(),
            ["checks"] = checks,
            ["findings"] = findings,
        };
    }
}

public sealed class CheckEngineOptions
{
    public string FindingSchema { get; init; } = "check-finding-v1";
    public string BaselineSchema { get; init; } = "check-baseline-v1";
    public string OpenFindingStatus { get; init; } = "open";
    public Func<string> UtcNow { get; init; } = () => DateTimeOffset.UtcNow.ToString("O");
    public Func<string, string> AcceptanceAssert { get; init; } = id => $"findings 中不含 {id}";
    public Func<object?, string> KeySelector { get; init; } = item => item?.ToString() ?? string.Empty;
}

public static class CheckRanking
{
    public static int SeverityRank(string? severity) => (severity ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "high" => 3,
        "medium" => 2,
        "low" => 1,
        _ => 0,
    };

    public static int StatusRank(string? status) => status switch
    {
        "alert" => 3,
        "insufficient-coverage" => 2,
        "watch" => 1,
        _ => 0,
    };
}
