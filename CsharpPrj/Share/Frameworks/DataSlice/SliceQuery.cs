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

    /// <summary>
    /// 区间净差（唯一差值实现）：首尾哈希 + 全量 op 统计；<c>before==after</c> 不再丢弃（标 <see cref="SliceDeltaEntry.NetNoop"/>）。
    /// <para>含真实缺口 ⇒ 不可判定；含 Bulk ⇒ 只能表级（键级判据不得使用）。</para>
    /// </summary>
    public static SliceDelta Delta(ISliceReadStore store, long loExclusive, long hiInclusive)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (hiInclusive < loExclusive)
        {
            return new SliceDelta(true, null, SliceGranularity.Key,
                Array.Empty<SliceDeltaEntry>(), new SliceDeltaStats(0, 0, 0, 0, 0, 0));
        }

        var changes = store.GetChanges(loExclusive, hiInclusive);
        if (HasMaterialGap(store, loExclusive, hiInclusive, out var reason))
        {
            return SliceDelta.Undecidable(reason);
        }

        var bulk = changes.Any(static c => c.Op == ChangeOp.Bulk || string.Equals(c.Key, "*", StringComparison.Ordinal));
        var entries = new List<SliceDeltaEntry>();
        var added = 0;
        var removed = 0;
        var changed = 0;
        var netNoop = 0;
        var nonInsert = 0;

        foreach (var group in changes
                     .GroupBy(c => (c.Table, c.Key))
                     .OrderBy(g => g.Key.Table, StringComparer.Ordinal)
                     .ThenBy(g => g.Key.Key, StringComparer.Ordinal))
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

            var isNoop = kind == ChangeKind.Changed && before == after;
            if (isNoop) netNoop++;
            switch (kind)
            {
                case ChangeKind.Added: added++; break;
                case ChangeKind.Removed: removed++; break;
                default: changed++; break;
            }

            nonInsert += ordered.Count(static c => c.Op != ChangeOp.Insert);
            var writerCount = ordered
                .Select(static c => c.Coordinates?.SegmentId)
                .Where(static id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .Count();

            entries.Add(new SliceDeltaEntry(
                group.Key.Table,
                group.Key.Key,
                kind,
                before,
                after,
                ordered.Count,
                ordered.Sum(static c => c.Bytes),
                ordered[0].Seq,
                ordered[^1].Seq,
                writerCount,
                isNoop));
        }

        var stats = new SliceDeltaStats(
            changes.Count,
            added,
            removed,
            changed,
            netNoop,
            entries.Select(static e => e.Table).Distinct(StringComparer.Ordinal).Count(),
            nonInsert,
            SliceIntegrity.CauseCoverage(changes));

        return new SliceDelta(true, null, bulk ? SliceGranularity.Table : SliceGranularity.Key, entries, stats);
    }

    /// <summary>
    /// 只读快照（不写文件）：键 → 最新哈希（null = 当前不存在）。缺口 ⇒ 不可判定（不伪造空集）。
    /// </summary>
    public static SliceSnapshot Snapshot(ISliceReadStore store, long seq)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (HasMaterialGap(store, 0, seq, out var reason))
        {
            return SliceSnapshot.Undecidable(reason);
        }

        var latest = new Dictionary<(string Table, string Key), ContentId?>();
        foreach (var change in store.GetChanges(0, seq))
        {
            latest[(change.Table, change.Key)] = change.Next;
        }

        return new SliceSnapshot(true, null, latest);
    }

    /// <summary>区间内是否存在真实缺口（陈旧/伪 gap 不算）。</summary>
    private static bool HasMaterialGap(ISliceReadStore store, long lo, long hi, out string reason)
    {
        reason = string.Empty;
        if (hi < lo) return false;

        var candidates = new List<GapRecord>();
        foreach (var gap in store.GetGaps())
        {
            if (gap.SeqHi >= lo && gap.SeqLo <= hi) candidates.Add(gap);
        }

        if (candidates.Count == 0) return false;

        // MaterialGaps 要求严格升序无重复：先归一（重复 seq = 账本损坏，读取面另计，不在差值判据里抛）。
        var all = store.GetChanges(0, hi)
            .OrderBy(static c => c.Seq)
            .GroupBy(static c => c.Seq)
            .Select(static g => g.First())
            .ToList();

        foreach (var gap in SliceIntegrity.MaterialGaps(all, candidates))
        {
            if (gap.SeqLo <= hi && gap.SeqHi >= lo)
            {
                reason = $"gap:{gap.SeqLo}-{gap.SeqHi}:{gap.Reason}";
                return true;
            }
        }

        return false;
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
