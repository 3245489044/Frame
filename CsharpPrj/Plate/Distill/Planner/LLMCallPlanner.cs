using System;
using System.Collections.Generic;
using System.Globalization;

namespace Plate.Distill;

public sealed record LLMCallPlannerInput(
    IReadOnlyList<DistillRecord> Records,
    int MaxTokens,
    double MinExpectedValue = 0d,
    int MaxBatchRecords = 10);

public sealed record LLMCallBatch(
    string BatchId,
    IReadOnlyList<string> RecordIds,
    int EstimatedTokens);

public sealed record LLMCallPlan(
    IReadOnlyList<LLMCallBatch> Batches,
    IReadOnlyList<DistillDrop> Drops,
    IReadOnlyList<DistillWarning> Warnings,
    int EstimatedTokens,
    bool BudgetExhausted);

/// <summary>DeepSeek API 调用计划（机械提效）：精确去重 → 预算/阈值筛选 → 分组批量；不调用 API、不作语义判定。</summary>
public static class LLMCallPlanner
{
    public static LLMCallPlan Plan(LLMCallPlannerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.MaxTokens <= 0) throw new ArgumentOutOfRangeException(nameof(input.MaxTokens));
        if (input.MaxBatchRecords <= 0) throw new ArgumentOutOfRangeException(nameof(input.MaxBatchRecords));

        var dedupe = DistillDeduplicator.Dedupe(input.Records ?? Array.Empty<DistillRecord>());
        var drops = new List<DistillDrop>(dedupe.Drops);
        var warnings = new List<DistillWarning>(dedupe.Warnings);
        var batches = new List<LLMCallBatch>();
        var currentIds = new List<string>();
        var currentTokens = 0;
        var totalTokens = 0;
        var exhausted = false;

        void FlushBatch()
        {
            if (currentIds.Count == 0) return;
            var id = "batch-" + (batches.Count + 1).ToString(CultureInfo.InvariantCulture);
            batches.Add(new LLMCallBatch(id, currentIds.ToArray(), currentTokens));
            currentIds.Clear();
            currentTokens = 0;
        }

        foreach (var record in dedupe.Unique)
        {
            if (string.IsNullOrWhiteSpace(record.RecordId) || record.TokenEstimate < 0)
            {
                warnings.Add(new DistillWarning("record-invalid", record.RecordId, "invalid record id or token estimate"));
                drops.Add(new DistillDrop(record.RecordId ?? string.Empty, "invalid-record"));
                continue;
            }
            if (record.TokenEstimate > input.MaxTokens || totalTokens + record.TokenEstimate > input.MaxTokens)
            {
                drops.Add(new DistillDrop(record.RecordId, "budget-exhausted"));
                exhausted = true;
                continue;
            }
            if (record.Confidence < input.MinExpectedValue)
            {
                drops.Add(new DistillDrop(record.RecordId, "low-expected-value"));
                continue;
            }
            if (currentIds.Count >= input.MaxBatchRecords)
                FlushBatch();
            currentIds.Add(record.RecordId);
            currentTokens += record.TokenEstimate;
            totalTokens += record.TokenEstimate;
        }
        FlushBatch();

        return new LLMCallPlan(batches, drops, warnings, totalTokens, exhausted);
    }
}
