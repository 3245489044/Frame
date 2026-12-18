using System;
using System.Collections.Generic;
using System.Linq;

namespace Plate.Distill;

public enum DecayStage
{
    Full = 0,
    SummaryOnly = 1,
    HashOnly = 2,
    Purge = 3,
}

public sealed record RetentionWindow(int? Days = null, int? MaxCount = null, int? Rounds = null);

public sealed record DecayRule(
    string Kind,
    RetentionWindow Retention,
    DecayStage Stage,
    bool Protected = false);

/// <summary>衰减方向/策略（写入提示词由 LLM 决策；框架只做机械候选枚举）。</summary>
public sealed record DecayPolicy(
    string PolicyVersion,
    IReadOnlyList<DecayRule> Rules,
    string? DirectionText = null);

public sealed record DecayCandidate(
    string RecordId,
    string Kind,
    DateTimeOffset ObservedAtUtc,
    int TokenEstimate,
    int Rounds = 0,
    bool Protected = false);

public sealed record DecayEvaluation(
    IReadOnlyList<DecayCandidate> Candidates,
    IReadOnlyList<DistillDrop> Drops,
    IReadOnlyList<DistillWarning> Warnings);

/// <summary>纯机械候选枚举：按 RetentionWindow 的 Days/MaxCount/Rounds 筛出“可考虑衰减”的记录并保护原始证据。</summary>
public static class DecayPolicyEvaluator
{
    public static DecayEvaluation EnumerateCandidates(
        IReadOnlyList<DecayCandidate> records,
        DecayPolicy policy,
        DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(policy);
        var rules = new Dictionary<string, DecayRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in policy.Rules ?? Array.Empty<DecayRule>())
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Kind)) continue;
            rules.TryAdd(rule.Kind, rule);
        }

        var candidates = new List<DecayCandidate>();
        var drops = new List<DistillDrop>();
        var warnings = new List<DistillWarning>();
        var overCount = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in records.Where(r => r is not null)
                     .GroupBy(r => r.Kind ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            if (!rules.TryGetValue(group.Key, out var rule)) continue;
            if (!rule.Retention.MaxCount.HasValue || rule.Retention.MaxCount.Value < 0) continue;
            var ordered = group
                .OrderByDescending(r => r.ObservedAtUtc)
                .ThenByDescending(r => r.RecordId, StringComparer.Ordinal)
                .ToList();
            foreach (var older in ordered.Skip(rule.Retention.MaxCount.Value))
                overCount.Add(older.RecordId);
        }

        foreach (var record in records)
        {
            if (record is null)
            {
                drops.Add(new DistillDrop(string.Empty, "null-candidate"));
                continue;
            }
            if (string.IsNullOrWhiteSpace(record.RecordId))
            {
                drops.Add(new DistillDrop(string.Empty, "invalid-record-id"));
                continue;
            }
            if (record.Protected)
            {
                drops.Add(new DistillDrop(record.RecordId, "protected-evidence"));
                continue;
            }
            if (!rules.TryGetValue(record.Kind ?? string.Empty, out var rule))
            {
                warnings.Add(new DistillWarning("decay-rule-missing", record.RecordId, "no decay rule for kind"));
                drops.Add(new DistillDrop(record.RecordId, "no-rule"));
                continue;
            }
            if (rule.Protected)
            {
                drops.Add(new DistillDrop(record.RecordId, "protected-evidence"));
                continue;
            }

            var retention = rule.Retention ?? new RetentionWindow();
            var expiredByDays = retention.Days.HasValue &&
                record.ObservedAtUtc <= asOfUtc.AddDays(-Math.Max(0, retention.Days.Value));
            var expiredByCount = retention.MaxCount.HasValue && overCount.Contains(record.RecordId);
            var expiredByRounds = retention.Rounds.HasValue && record.Rounds >= Math.Max(0, retention.Rounds.Value);
            if (!expiredByDays && !expiredByCount && !expiredByRounds)
            {
                drops.Add(new DistillDrop(record.RecordId, "not-eligible"));
                continue;
            }
            candidates.Add(record);
        }

        return new DecayEvaluation(candidates, drops, warnings);
    }

    public static string RenderDirection(DecayPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var lines = new List<string>
        {
            $"decayPolicy={policy.PolicyVersion}",
        };
        if (!string.IsNullOrWhiteSpace(policy.DirectionText)) lines.Add(policy.DirectionText!);
        foreach (var rule in policy.Rules ?? Array.Empty<DecayRule>())
        {
            if (rule is null) continue;
            lines.Add($"kind={rule.Kind};stage={rule.Stage};protected={rule.Protected};" +
                      $"days={rule.Retention?.Days?.ToString() ?? "*"};maxCount={rule.Retention?.MaxCount?.ToString() ?? "*"};" +
                      $"rounds={rule.Retention?.Rounds?.ToString() ?? "*"}");
        }
        return string.Join("\n", lines);
    }
}
