using System.Text.Json;

namespace Share.DataSlice;

/// <summary>
/// 六个查询语义的唯一实现（两种载体共用）：区间含缺口 ⇒ <c>⊥</c>（SL5），禁以「没有记录」暗示「没有变更」。
/// </summary>
public static class SliceQuery
{
    public static IReadOnlyList<ChangeRecord> Changes(ISliceReadStore store, long fromExclusive, long toInclusive)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.GetChanges(fromExclusive, toInclusive);
    }

    public static IReadOnlyList<ChangeRecord> History(ISliceReadStore store, string table, string key)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.GetHistory(table, key);
    }

    public static SliceState StateAt(ISliceReadStore store, string table, string key, long seq)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (HasGap(store, 0, seq, out var reason)) return SliceState.Undecidable(reason);

        var last = store.GetHistory(table, key).LastOrDefault(c => c.Seq <= seq);
        return last is null
            ? new SliceState(true, null, null)
            : new SliceState(true, last.Next, null);
    }

    public static SliceDiff Diff(ISliceReadStore store, long fromExclusive, long toInclusive)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (HasGap(store, fromExclusive, toInclusive, out var reason))
        {
            return new SliceDiff(false, reason, Array.Empty<SliceDiffEntry>());
        }

        var entries = new List<SliceDiffEntry>();
        var groups = store.GetChanges(fromExclusive, toInclusive)
            .GroupBy(c => (c.Table, c.Key))
            .OrderBy(g => g.Key.Table, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Key, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            var ordered = group.OrderBy(c => c.Seq).ToList();
            var before = ordered[0].Prev;
            var after = ordered[^1].Next;

            var kind = (before, after) switch
            {
                (null, not null) => ChangeKind.Added,
                (not null, null) => ChangeKind.Removed,
                _ => ChangeKind.Changed,
            };

            if (kind == ChangeKind.Changed && before == after) continue;

            entries.Add(new SliceDiffEntry(group.Key.Table, group.Key.Key, kind, before, after));
        }

        return new SliceDiff(true, null, entries);
    }

    /// <summary>按 cause 中的 <c>scope</c> 值取时间线（内核不解释 scope 语义，只做泛型 JSON 取值）。</summary>
    public static IReadOnlyList<ChangeRecord> Timeline(ISliceReadStore store, string scopeName)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (string.IsNullOrWhiteSpace(scopeName)) return Array.Empty<ChangeRecord>();

        var result = new List<ChangeRecord>();
        foreach (var change in store.GetChanges(0, store.GetMaxSeq()))
        {
            if (CauseScopeMatches(change.CauseJson, scopeName)) result.Add(change);
        }

        return result;
    }

    public static SliceMaterializeResult Materialize(ISliceReadStore store, long seq, ISliceMaterializeSink sink)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sink);

        if (HasGap(store, 0, seq, out var reason))
        {
            return new SliceMaterializeResult(false, reason, 0);
        }

        var latest = new Dictionary<(string Table, string Key), ContentId?>();
        foreach (var change in store.GetChanges(0, seq))
        {
            latest[(change.Table, change.Key)] = change.Next;
        }

        var written = 0;
        foreach (var pair in latest.OrderBy(p => p.Key.Table, StringComparer.Ordinal)
                     .ThenBy(p => p.Key.Key, StringComparer.Ordinal))
        {
            if (pair.Value is not { } hash) continue;
            var content = store.GetBlob(hash);
            if (content is null) return new SliceMaterializeResult(false, "blob-missing:" + hash.Hash, written);
            sink.Write(pair.Key.Table, pair.Key.Key, content);
            written++;
        }

        return new SliceMaterializeResult(true, null, written);
    }

    public static bool HasGap(ISliceReadStore store, long lo, long hi, out string reason)
    {
        reason = string.Empty;
        if (hi < lo) return false;

        foreach (var gap in store.GetGaps())
        {
            if (gap.SeqLo <= hi && gap.SeqHi >= lo)
            {
                reason = $"gap:{gap.SeqLo}-{gap.SeqHi}:{gap.Reason}";
                return true;
            }
        }

        return false;
    }

    private static bool CauseScopeMatches(string? causeJson, string scopeName)
    {
        if (string.IsNullOrWhiteSpace(causeJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(causeJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name, "scope", StringComparison.OrdinalIgnoreCase)) continue;
                return property.Value.ValueKind == JsonValueKind.String
                       && string.Equals(property.Value.GetString(), scopeName, StringComparison.Ordinal);
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return false;
    }
}
