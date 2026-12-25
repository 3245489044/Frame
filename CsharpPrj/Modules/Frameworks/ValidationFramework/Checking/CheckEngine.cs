using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace ValidationFramework.Checking;

public static class CheckEngine<TItem, TProbe>
    where TProbe : class
{
    public static CheckEvaluation<TItem, TProbe> Evaluate(
        IEnumerable<CheckDefinition<TItem, TProbe>> checks,
        IReadOnlyList<TItem> facts,
        TProbe? queryProbe = null,
        CheckEngineOptions? options = null)
    {
        var effective = options ?? new CheckEngineOptions();
        var evaluation = new CheckEvaluation<TItem, TProbe> { Options = effective };
        var surfaceOrder = new List<string>();
        var surfaces = new Dictionary<string, SurfaceAccumulator>(StringComparer.Ordinal);

        foreach (var check in checks)
        {
            var result = EvaluateCheck(check, facts, queryProbe, effective);
            evaluation.Checks.Add(result);
            if (result.Finding is not null) evaluation.Findings.Add(result.Finding);

            if (!surfaces.TryGetValue(check.Surface, out var surface))
            {
                surface = new SurfaceAccumulator(check.Surface);
                surfaces[check.Surface] = surface;
                surfaceOrder.Add(check.Surface);
            }
            surface.Checks++;
            surface.Details.Add(new JsonObject
            {
                ["id"] = check.Id,
                ["severity"] = check.Severity,
                ["scope"] = check.Scope.ToString().ToLowerInvariant(),
                ["status"] = result.Status,
                ["eligible"] = result.Eligible,
                ["violating"] = result.Violating,
                ["rate"] = result.Rate is null ? null : JsonValue.Create(result.Rate.Value),
            });
            foreach (var key in result.EvaluatedKeys) surface.EvaluatedRuns.Add(key);
            foreach (var key in result.ViolatingKeys) surface.ViolatingRuns.Add(key);
            if (check.Scope == CheckScope.Population)
            {
                if (result.Eligible > surface.PopulationEligible) surface.PopulationEligible = result.Eligible;
                if (result.Violating > surface.PopulationViolating) surface.PopulationViolating = result.Violating;
            }
            if (result.Finding is not null)
                surface.Findings.Add(CheckJson.GetString(result.Finding, "id", string.Empty) ?? string.Empty);
            if (CheckRanking.StatusRank(result.Status) > CheckRanking.StatusRank(surface.Status))
                surface.Status = result.Status;
        }

        foreach (var name in surfaceOrder)
        {
            var surface = surfaces[name];
            var findingsArray = new JsonArray();
            foreach (var id in surface.Findings) findingsArray.Add(id);
            var details = new JsonArray();
            foreach (var detail in surface.Details) details.Add(detail.DeepClone());
            evaluation.Surfaces.Add(new JsonObject
            {
                ["surface"] = surface.Surface,
                ["status"] = surface.Status,
                ["checks"] = surface.Checks,
                ["evaluatedRuns"] = surface.EvaluatedRuns.Count,
                ["violatingRuns"] = surface.ViolatingRuns.Count,
                ["populationEligible"] = surface.PopulationEligible,
                ["populationViolating"] = surface.PopulationViolating,
                ["findings"] = findingsArray,
                ["details"] = details,
            });
        }

        evaluation.Summary["checks"] = evaluation.Checks.Count;
        evaluation.Summary["surfaces"] = evaluation.Surfaces.Count;
        evaluation.Summary["findings"] = evaluation.Findings.Count;
        evaluation.Summary["high"] = evaluation.Findings.Count(f =>
            CheckJson.GetString(f, "severity", string.Empty) == "high");
        evaluation.Summary["medium"] = evaluation.Findings.Count(f =>
            CheckJson.GetString(f, "severity", string.Empty) == "medium");
        evaluation.Summary["low"] = evaluation.Findings.Count(f =>
            CheckJson.GetString(f, "severity", string.Empty) == "low");
        evaluation.Summary["insufficientChecks"] = evaluation.Checks.Count(r => r.Status == "insufficient-coverage");
        return evaluation;
    }

    public static CheckResult<TItem, TProbe> EvaluateCheck(
        CheckDefinition<TItem, TProbe> check,
        IReadOnlyList<TItem> facts,
        TProbe? queryProbe,
        CheckEngineOptions? options = null)
    {
        var effective = options ?? new CheckEngineOptions();
        var eligible = 0;
        var violating = 0;
        double? observedRate = null;
        object evidence = new Dictionary<string, object?>();
        var examples = new List<object?>();
        var evaluatedKeys = new List<string>();
        var violatingKeys = new List<string>();

        if (check.Scope == CheckScope.Population)
        {
            var observed = check.PopulationTest?.Invoke(facts) ?? new CheckObservation();
            eligible = observed.Eligible;
            violating = observed.Violating;
            evidence = observed.Evidence ?? new Dictionary<string, object?>();
            examples = observed.Examples;
            observedRate = observed.ObservedRate;
        }
        else if (check.Scope == CheckScope.Query)
        {
            try
            {
                if (queryProbe is null) throw new InvalidOperationException("查询上下文缺失");
                var observed = check.QueryTest?.Invoke(queryProbe) ?? new CheckObservation();
                eligible = observed.Eligible;
                violating = observed.Violating;
                evidence = observed.Evidence ?? new Dictionary<string, object?>();
                examples = observed.Examples;
                if (eligible > 0) evaluatedKeys.Add(check.Id);
                if (violating > 0) violatingKeys.Add(check.Id);
            }
            catch (Exception ex)
            {
                eligible = 0;
                violating = 0;
                evidence = new Dictionary<string, object?> { ["probeError"] = ex.Message };
                examples = new List<object?>();
            }
        }
        else
        {
            foreach (var run in facts)
            {
                var applies = check.Applies is null || check.Applies(run);
                if (!applies) continue;
                eligible++;
                var key = effective.KeySelector(run);
                evaluatedKeys.Add(key);
                var itemEvidence = check.Test?.Invoke(run);
                if (itemEvidence is not null)
                {
                    violating++;
                    violatingKeys.Add(key);
                    if (examples.Count < 5) examples.Add(key);
                    if (evidence is IDictionary<string, object?> dict && dict.Count == 0)
                        evidence = itemEvidence;
                }
            }
        }

        double? rate;
        if (observedRate is not null) rate = Math.Round(observedRate.Value, 4);
        else if (eligible > 0) rate = Math.Round((double)violating / eligible, 4);
        else rate = null;

        string status;
        if (eligible < check.MinEligible) status = "insufficient-coverage";
        else if (violating > 0) status = check.Severity == "low" ? "watch" : "alert";
        else status = "clean";

        JsonObject? finding = null;
        if (status != "insufficient-coverage" && violating > 0)
        {
            finding = new JsonObject
            {
                ["schema"] = effective.FindingSchema,
                ["id"] = check.Id,
                ["surface"] = check.Surface,
                ["scope"] = check.Scope.ToString().ToLowerInvariant(),
                ["severity"] = check.Severity,
                ["framework"] = check.Framework,
                ["status"] = effective.OpenFindingStatus,
                ["occurrences"] = violating,
                ["eligible"] = eligible,
                ["violationRate"] = rate is null ? null : JsonValue.Create(rate.Value),
                ["examples"] = CheckJson.ToNode(examples),
                ["evidence"] = CheckJson.ToNode(evidence),
                ["description"] = check.Description,
                ["acceptance"] = new JsonObject
                {
                    ["command"] = check.Acceptance,
                    ["assert"] = effective.AcceptanceAssert(check.Id),
                },
            };
        }

        return new CheckResult<TItem, TProbe>
        {
            Definition = check,
            Eligible = eligible,
            Violating = violating,
            Rate = rate,
            Status = status,
            Evidence = evidence,
            Examples = examples,
            EvaluatedKeys = evaluatedKeys,
            ViolatingKeys = violatingKeys,
            Finding = finding,
        };
    }

    public static (List<JsonObject> Regressions, List<JsonObject> Improvements) CompareBaseline(
        JsonObject current, JsonObject baseline)
    {
        var regressions = new List<JsonObject>();
        var improvements = new List<JsonObject>();
        var currentChecks = CheckJson.GetObject(current, "checks");
        var beforeChecks = CheckJson.GetObject(baseline, "checks");
        if (currentChecks is not null && beforeChecks is not null)
        {
            foreach (var pair in currentChecks)
            {
                if (pair.Value is not JsonObject now) continue;
                var id = pair.Key;
                if (!beforeChecks.TryGetPropertyValue(id, out var beforeNode) || beforeNode is not JsonObject before)
                {
                    var status = CheckJson.GetString(now, "status", string.Empty);
                    if (status is "alert" or "watch")
                    {
                        regressions.Add(new JsonObject
                        {
                            ["kind"] = "new-check",
                            ["check"] = id,
                            ["status"] = status,
                        });
                    }
                    continue;
                }
                var nowStatus = CheckJson.GetString(now, "status", string.Empty);
                var beforeStatus = CheckJson.GetString(before, "status", string.Empty);
                var nowRank = CheckRanking.StatusRank(nowStatus);
                var beforeRank = CheckRanking.StatusRank(beforeStatus);
                if (nowRank > beforeRank)
                {
                    regressions.Add(new JsonObject
                    {
                        ["kind"] = "status-worsened",
                        ["check"] = id,
                        ["before"] = beforeStatus,
                        ["now"] = nowStatus,
                    });
                }
                else if (nowRank < beforeRank)
                {
                    improvements.Add(new JsonObject
                    {
                        ["kind"] = "status-improved",
                        ["check"] = id,
                        ["before"] = beforeStatus,
                        ["now"] = nowStatus,
                    });
                }
                var nowRate = CheckJson.GetDouble(now, "rate");
                var beforeRate = CheckJson.GetDouble(before, "rate");
                var nowEligible = CheckJson.GetInt(now, "eligible", 0);
                var beforeEligible = CheckJson.GetInt(before, "eligible", 0);
                if (nowRate is not null && beforeRate is not null &&
                    nowEligible >= 5 && beforeEligible >= 5 &&
                    nowRate.Value - beforeRate.Value >= 0.1)
                {
                    regressions.Add(new JsonObject
                    {
                        ["kind"] = "rate-up",
                        ["check"] = id,
                        ["before"] = JsonValue.Create(beforeRate.Value),
                        ["now"] = JsonValue.Create(nowRate.Value),
                        ["eligible"] = new JsonObject
                        {
                            ["before"] = beforeEligible,
                            ["now"] = nowEligible,
                        },
                    });
                }
            }
        }

        var currentFindings = CheckJson.GetObject(current, "findings");
        var beforeFindings = CheckJson.GetObject(baseline, "findings");
        if (currentFindings is not null)
        {
            foreach (var pair in currentFindings)
            {
                if (pair.Value is not JsonObject now) continue;
                var id = pair.Key;
                var beforeExists = beforeFindings is not null && beforeFindings.ContainsKey(id);
                var severity = CheckJson.GetString(now, "severity", string.Empty);
                if (!beforeExists && severity is "high" or "medium")
                {
                    regressions.Add(new JsonObject
                    {
                        ["kind"] = "new-finding",
                        ["finding"] = id,
                        ["severity"] = severity,
                        ["occurrences"] = CheckJson.GetInt(now, "occurrences", 0),
                    });
                }
            }
        }
        if (beforeFindings is not null && currentChecks is not null)
        {
            foreach (var pair in beforeFindings)
            {
                var id = pair.Key;
                if (!currentChecks.ContainsKey(id)) continue;
                if (currentFindings is null || !currentFindings.ContainsKey(id))
                {
                    improvements.Add(new JsonObject
                    {
                        ["kind"] = "finding-closed",
                        ["finding"] = id,
                    });
                }
            }
        }
        return (regressions, improvements);
    }

    private sealed class SurfaceAccumulator
    {
        public SurfaceAccumulator(string surface) => Surface = surface;
        public string Surface { get; }
        public string Status { get; set; } = "clean";
        public int Checks { get; set; }
        public HashSet<string> EvaluatedRuns { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ViolatingRuns { get; } = new(StringComparer.Ordinal);
        public int PopulationEligible { get; set; }
        public int PopulationViolating { get; set; }
        public List<string> Findings { get; } = new();
        public List<JsonObject> Details { get; } = new();
    }
}
