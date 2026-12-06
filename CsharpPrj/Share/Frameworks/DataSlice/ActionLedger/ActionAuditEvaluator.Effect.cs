using System;
using System.Collections.Generic;
using System.Linq;
using Share.ActionLedger;

namespace Share.ActionLedger.Audit;

public static partial class ActionAuditEvaluator
{
    /// <summary>由动作账生成整体效果事实（目标态 + 增益 + 效率）。</summary>
    public static RunEffectFacts BuildEffect(
        string runId,
        IReadOnlyList<ActionExpectation> expectations,
        IReadOnlyList<ActionRecord> actions,
        IReadOnlySet<string>? allowedOrphanKinds = null)
    {
        var verdict = Evaluate(expectations, actions, allowedOrphanKinds);
        var latest = Latest(actions).Values.ToList();

        var expectedActions = expectations
            .Where(static e => !e.ExpectNone)
            .Sum(static e => e.Requirements.Count(static r => r.Kind == ActionRequirementKind.RequireAction));

        var gainExpected = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var requirement in expectations.SelectMany(static e => e.Requirements))
        {
            if (requirement.Kind == ActionRequirementKind.RequireGain && requirement.Table is { Length: > 0 } table)
                gainExpected[table] = gainExpected.TryGetValue(table, out var prior) ? prior + requirement.Min : requirement.Min;
        }

        var gainActual = latest
            .Where(static a => a.TargetTable is { Length: > 0 })
            .GroupBy(static a => a.TargetTable!, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.Ordinal);

        var efficiency = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["llm.calls"] = latest.Count(static a => a.Kind == "llm.invoke"),
            ["tool.calls"] = latest.Count(static a => a.Kind == "tool.invoke"),
            ["retries"] = latest.Count(static a => !string.IsNullOrWhiteSpace(a.RetryOf)),
            ["netNoop"] = latest.Count(static a => a.Outcome == ActionOutcome.Noop),
        };

        var openActions = latest.Where(static a => !a.IsTerminal).Select(static a => a.ActionId).ToList();
        var openLlm = latest.Where(static a => !a.IsTerminal && a.Kind == "llm.invoke")
            .Select(static a => a.ActionId).ToList();

        var outcomes = latest.Select(static a => a.Outcome).ToList();
        var runOutcome = outcomes.Contains(ActionOutcome.Failed) ? "failed"
            : outcomes.Contains(ActionOutcome.Cancelled) ? "cancelled"
            : outcomes.Contains(ActionOutcome.TimedOut) ? "failed"
            : openActions.Count > 0 ? "incomplete"
            : "completed";

        var goal = verdict.State switch
        {
            ActionVerdictState.Pass => "TS",
            ActionVerdictState.Fail => "TM",
            _ => "Undecidable",
        };

        return new RunEffectFacts(
            runId,
            goal,
            runOutcome,
            expectedActions,
            latest.Count,
            verdict.Missing,
            verdict.Orphans,
            openActions,
            openLlm,
            gainExpected,
            gainActual,
            efficiency);
    }

    private sealed class EmptySet : IReadOnlySet<string>
    {
        public static EmptySet Instance { get; } = new();

        public int Count => 0;
        public bool Contains(string item) => false;
        public bool IsProperSubsetOf(IEnumerable<string> other) => other.Any();
        public bool IsProperSupersetOf(IEnumerable<string> other) => false;
        public bool IsSubsetOf(IEnumerable<string> other) => true;
        public bool IsSupersetOf(IEnumerable<string> other) => !other.Any();
        public bool Overlaps(IEnumerable<string> other) => false;
        public bool SetEquals(IEnumerable<string> other) => !other.Any();
        public IEnumerator<string> GetEnumerator() => Enumerable.Empty<string>().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
