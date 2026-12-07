using System;
using System.Collections.Generic;
using System.Linq;
using Share.ActionLedger;

namespace Share.ActionLedger.Audit;

/// <summary>
/// 动作/期望裁决（纯函数）：输入动作账与声明，输出三态 + 点名清单。
/// <para>判据载体 = 动作行结构事实；禁读取执行者叙述。</para>
/// </summary>
public static partial class ActionAuditEvaluator
{
    /// <summary>按 ActionId 取最后一行（append-only：begin → terminal）。</summary>
    public static IReadOnlyDictionary<string, ActionRecord> Latest(IReadOnlyList<ActionRecord> actions)
        => actions
            .GroupBy(static r => r.ActionId, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.Last(), StringComparer.Ordinal);

    public static ActionVerdict Evaluate(
        IReadOnlyList<ActionExpectation> expectations,
        IReadOnlyList<ActionRecord> actions,
        IReadOnlySet<string>? allowedOrphanKinds = null)
    {
        ArgumentNullException.ThrowIfNull(expectations);
        ArgumentNullException.ThrowIfNull(actions);

        var all = Latest(actions).Values.ToList();
        var violations = new List<string>();
        var missing = new List<string>();
        var open = new List<string>();
        var orphans = new List<string>();

        foreach (var expectation in expectations)
        {
            if (expectation.ExpectNone)
            {
                if (all.Count > 0)
                    violations.Add("expect-none:" + expectation.Step + ":actions=" + all.Count);
                continue;
            }

            foreach (var requirement in expectation.Requirements)
                EvaluateOne(expectation.Step, requirement, all, allowedOrphanKinds, violations, missing, open, orphans);
        }

        if (open.Count > 0) violations.AddRange(open.Select(static o => "open:" + o));
        if (orphans.Count > 0) violations.AddRange(orphans.Select(static o => "orphan:" + o));

        var state = violations.Count == 0 && missing.Count == 0
            ? ActionVerdictState.Pass
            : ActionVerdictState.Fail;
        return new ActionVerdict(state, violations, missing, open, orphans);
    }

    private static void EvaluateOne(
        string step,
        ActionRequirement requirement,
        IReadOnlyList<ActionRecord> all,
        IReadOnlySet<string>? allowedOrphanKinds,
        List<string> violations,
        List<string> missing,
        List<string> open,
        List<string> orphans)
    {
        switch (requirement.Kind)
        {
            case ActionRequirementKind.RequireAction:
                if (string.IsNullOrWhiteSpace(requirement.Action))
                {
                    violations.Add("require-action:empty-kind@" + step);
                    return;
                }

                var matched = all.Where(a => string.Equals(a.Kind, requirement.Action, StringComparison.Ordinal));
                if (requirement.OutcomeIn is { Count: > 0 } outcomes)
                    matched = matched.Where(a => outcomes.Contains(a.Outcome));
                var count = matched.Count();
                if (count < requirement.Min)
                    missing.Add($"{requirement.Action}@{step} expected>={requirement.Min} actual={count}");
                return;

            case ActionRequirementKind.RequireGain:
                if (string.IsNullOrWhiteSpace(requirement.Table))
                {
                    violations.Add("require-gain:empty-table@" + step);
                    return;
                }

                var gain = all.Count(a =>
                    string.Equals(a.TargetTable, requirement.Table, StringComparison.Ordinal)
                    && a.Outcome is ActionOutcome.Completed or ActionOutcome.Noop);
                if (gain < requirement.Min)
                    missing.Add($"{requirement.Table}@{step} expected>={requirement.Min} actual={gain}");
                return;

            case ActionRequirementKind.NoOpenAction:
                foreach (var action in all)
                {
                    if (action.IsTerminal) continue;
                    if (requirement.Action is null
                        || string.Equals(action.Kind, requirement.Action, StringComparison.Ordinal))
                        open.Add(action.ActionId + "@" + action.Kind);
                }

                return;

            case ActionRequirementKind.NoSilentAction:
                if (requirement.Actions is { Count: > 0 } silentKinds)
                {
                    foreach (var kind in silentKinds)
                    {
                        if (!all.Any(a => string.Equals(a.Kind, kind, StringComparison.Ordinal)))
                            missing.Add(kind + "@" + step);
                    }
                }

                return;

            case ActionRequirementKind.NoOrphanAction:
                var allowed = allowedOrphanKinds ?? EmptySet.Instance;
                foreach (var action in all)
                {
                    if (!string.IsNullOrWhiteSpace(action.TargetTable)) continue;
                    if (allowed.Contains(action.Kind)) continue;
                    orphans.Add(action.ActionId + "@" + action.Kind);
                }

                return;
        }
    }

    /// <summary>空孤儿白名单（只读集合；不参与任何写语义）。</summary>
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
