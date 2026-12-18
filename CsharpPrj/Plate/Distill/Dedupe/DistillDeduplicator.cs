using System;
using System.Collections.Generic;

namespace Plate.Distill;

public sealed record DistillDedupeResult(
    IReadOnlyList<DistillRecord> Unique,
    IReadOnlyList<DistillDrop> Drops,
    IReadOnlyList<DistillWarning> Warnings);

/// <summary>机械精确去重：仅按 ContentDigest 与 RecordId 归并（统一原文），不做语义去重。</summary>
public static class DistillDeduplicator
{
    public static DistillDedupeResult Dedupe(IEnumerable<DistillRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var unique = new List<DistillRecord>();
        var drops = new List<DistillDrop>();
        var warnings = new List<DistillWarning>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenDigests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            if (record is null)
            {
                drops.Add(new DistillDrop(string.Empty, "null-record"));
                continue;
            }
            if (string.IsNullOrWhiteSpace(record.RecordId))
            {
                warnings.Add(new DistillWarning("record-invalid", null, "recordId is empty"));
                drops.Add(new DistillDrop(string.Empty, "invalid-record-id"));
                continue;
            }
            if (!seenIds.Add(record.RecordId))
            {
                drops.Add(new DistillDrop(record.RecordId, "duplicate-record-id"));
                continue;
            }
            if (string.IsNullOrWhiteSpace(record.ContentDigest))
            {
                warnings.Add(new DistillWarning("missing-content-digest", record.RecordId, "contentDigest is empty; dedupe falls back to recordId"));
                unique.Add(record);
                continue;
            }
            if (!seenDigests.Add(record.ContentDigest!))
            {
                drops.Add(new DistillDrop(record.RecordId, "duplicate-digest"));
                continue;
            }
            unique.Add(record);
        }
        return new DistillDedupeResult(unique, drops, warnings);
    }
}
