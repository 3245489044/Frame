using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Share.DataSlice.Audit;

/// <summary>切面维度选择器（中性字段；原因字段键由消费方提供）。</summary>
public sealed record SliceAspectDimensions
{
    public IReadOnlyList<string> Tables { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> KeyPrefixes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ChangeOp>? Ops { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? CauseFields { get; init; }
    /// <summary>字段匹配：任一原因键或坐标字段命中即可（满足选择器“原因优先/坐标回退”口径）。</summary>
    public IReadOnlyList<SliceAspectFieldFilter>? Fields { get; init; }
    /// <summary>分组维度：table / op / kind / role / cause.&lt;字段名&gt;；空 = 单组。</summary>
    public IReadOnlyList<string> GroupBy { get; init; } = Array.Empty<string>();
}

public sealed record SliceAspectFieldFilter
{
    public IReadOnlyList<string> CauseKeys { get; init; } = Array.Empty<string>();
    /// <summary>坐标回退字段名：scopeId / segmentId / ordinal / actorId。</summary>
    public string? Coordinate { get; init; }
    public IReadOnlyList<string> Values { get; init; } = Array.Empty<string>();
    public bool IgnoreCase { get; init; }
}

public sealed record SliceAspectRequest
{
    public long? SeqLoExclusive { get; init; }
    public long? SeqHiInclusive { get; init; }
    public IReadOnlyList<SliceRef>? Refs { get; init; }
    public SliceAspectDimensions Dimensions { get; init; } = new();
    public SliceAuditDeclaration? Declaration { get; init; }
    public string? ContractName { get; init; }
    public bool IncludeNoop { get; init; } = true;
    public bool IncludeCoverage { get; init; } = true;
    public int MaxChanges { get; init; } = 5000;
    public int MaxGroups { get; init; } = 64;
    public int MaxEvidence { get; init; } = 200;
    public IReadOnlyList<Share.ActionLedger.Audit.GainSample>? GainSamples { get; init; }
}

public enum SliceAspectDecidability
{
    Decidable = 0,
    Partial = 1,
    Undecidable = 2,
}

public sealed record SliceAspectEvidence(
    string Table,
    string Key,
    long Seq,
    string CommitId,
    string? PrevHash,
    string? NextHash,
    string? Digest);

public sealed record SliceAspectDeltaStats(
    int Changes,
    int Added,
    int Removed,
    int Changed,
    int ChangedKeys,
    int NetNoop,
    int Tables,
    int NonInsertOps,
    double CauseCoverage,
    long Bytes,
    int WriterCount);

public sealed record SliceAspectMetric(string Name, double Value, string? Unit = null, string? Reason = null);

public sealed record SliceAspectGroup(
    string Key,
    string Dimension,
    SliceAspectDeltaStats Stats,
    IReadOnlyList<SliceAspectMetric> Metrics,
    IReadOnlyList<SliceAspectEvidence> Evidence,
    bool Truncated);

public sealed record SliceAspectVerdict(
    SliceAspectDecidability Decidability,
    string? Reason,
    SliceGranularity Granularity,
    IReadOnlyList<SliceAspectEvidence> Evidence)
{
    public bool Decidable => Decidability == SliceAspectDecidability.Decidable;
}

public sealed record SliceAspectFacts(
    string Schema,
    long SeqLoExclusive,
    long SeqHiInclusive,
    SliceGapVerdict GapVerdict,
    CoverageVerdict CoverageVerdict,
    int MaterialGaps,
    int Holes,
    int Duplicates,
    SliceAspectDeltaStats Stats,
    IReadOnlyDictionary<string, double> Metrics,
    IReadOnlyList<SliceAspectGroup> Groups,
    SliceVerdict? ContractVerdict,
    Share.ActionLedger.Audit.AspectGainReport? Gain,
    SliceAspectVerdict Verdict,
    IReadOnlyList<string> Warnings,
    bool Truncated,
    string? NextCursor,
    string FactsDigest);

public sealed record SliceAspectResult(
    bool Ok,
    SliceAspectFacts? Facts,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static SliceAspectResult Success(SliceAspectFacts facts)
        => new(true, facts ?? throw new ArgumentNullException(nameof(facts)), null, null);

    public static SliceAspectResult Fail(string code, string message)
        => new(false, null, code, message);
}

/// <summary>
/// 切面事实计算（只读纯逻辑）：窗口/引用 → 过滤 → 完整性/覆盖 → 变更/效果/合同/增益指标 → 分组证据。
/// 不写账本、不返回正文；缺口/截断/未知必须显式进入 Verdict 与 warnings。
/// </summary>
public static class SliceAspectCalculator
{
    public const string Schema = "slice-aspect-v1";

    private const string MetricChanges = "changes";
    private const string MetricAdded = "added";
    private const string MetricRemoved = "removed";
    private const string MetricChanged = "changed";
    private const string MetricChangedKeys = "changed_keys";
    private const string MetricNetNoop = "net_noop";
    private const string MetricNetNoopRatio = "net_noop_ratio";
    private const string MetricNonInsertOps = "non_insert_ops";
    private const string MetricTables = "tables";
    private const string MetricBytes = "bytes";
    private const string MetricCauseCoverage = "cause_coverage";
    private const string MetricMaterialGaps = "material_gaps";
    private const string MetricHoles = "holes";
    private const string MetricDuplicates = "duplicates";
    private const string MetricCoverageIncomplete = "coverage_incomplete";
    private const string MetricTruthChanges = "truth_changes";
    private const string MetricProjectionChanges = "projection_changes";
    private const string MetricEffectsApplied = "effects_applied";
    private const string MetricEffectsRejected = "effects_rejected";
    private const string MetricEffectsNotFound = "effects_not_found";
    private const string MetricEffectsUndecidable = "effects_undecidable";
    private const string MetricAspectGainMemory = "aspect_gain_memory";
    private const string MetricAspectGainTool = "aspect_gain_tool";
    private const string MetricAspectGainControl = "aspect_gain_control";
    private const string MetricAspectGainFramework = "aspect_gain_framework";
    private const string MetricAspectGainMin = "aspect_gain_min";
    private const string MetricAspectGainSuspicious = "aspect_gain_suspicious";

    public static SliceAspectResult Evaluate(ISliceReadStore store, SliceAspectRequest request)
    {
        if (store is null) throw new ArgumentNullException(nameof(store));
        request ??= new SliceAspectRequest();
        if (request.MaxChanges <= 0) return SliceAspectResult.Fail("limit_invalid", "max-changes-invalid");
        if (request.MaxGroups <= 0) return SliceAspectResult.Fail("limit_invalid", "max-groups-invalid");
        if (request.MaxEvidence <= 0) return SliceAspectResult.Fail("limit_invalid", "max-evidence-invalid");

        var warnings = new List<string>();
        var refs = store.GetRefs() ?? Array.Empty<SliceRef>();
        if (!TryResolveWindow(request, refs, out var lo, out var hi, out var windowError))
            return SliceAspectResult.Fail("window_invalid", windowError!);
        if (hi is null)
        {
            var tail = store.GetChanges(0, long.MaxValue) ?? Array.Empty<ChangeRecord>();
            hi = tail.Count == 0 ? lo : tail.Max(static c => c.Seq);
        }
        if (lo < 0 || hi.Value < lo) return SliceAspectResult.Fail("window_invalid", "resolved-window-invalid");
        var resolvedHi = hi.Value;

        var allChanges = (store.GetChanges(lo, resolvedHi) ?? Array.Empty<ChangeRecord>())
            .OrderBy(static c => c.Seq)
            .ToList();
        var truncated = false;
        if (allChanges.Count > request.MaxChanges)
        {
            allChanges = allChanges.Take(request.MaxChanges).ToList();
            truncated = true;
            warnings.Add("changes-truncated:" + request.MaxChanges.ToString(CultureInfo.InvariantCulture));
        }

        var distinctAll = DistinctBySeq(allChanges);
        var gaps = store.GetGaps() ?? Array.Empty<GapRecord>();
        var gapVerdict = SliceIntegrity.GapVerdict(allChanges, gaps, lo, resolvedHi);
        var intersectingGaps = GapsIntersecting(gaps, lo, resolvedHi);
        var materialGapCount = gapVerdict.MaterialGapCount;
        if (distinctAll.Count > 0)
        {
            try
            {
                materialGapCount = SliceIntegrity.MaterialGaps(distinctAll, intersectingGaps).Count;
            }
            catch (ArgumentException ex)
            {
                warnings.Add("integrity-material-gap-failed:" + ex.Message);
            }
        }

        var duplicates = gapVerdict.Duplicates;
        var holes = gapVerdict.Holes;
        var coverageVerdict = CoverageVerdict.NotApplicable;
        if (request.IncludeCoverage)
        {
            try
            {
                IReadOnlyCollection<string>? required = request.Dimensions.Tables is { Count: > 0 }
                    ? request.Dimensions.Tables
                    : null;
                coverageVerdict = SliceIntegrity.CoverageVerdictOf(store.GetCoverageGaps(), required);
            }
            catch
            {
                coverageVerdict = CoverageVerdict.Unknown;
                warnings.Add("coverage-read-failed");
            }
        }

        var filtered = new List<ChangeRecord>();
        var causeCache = new Dictionary<long, JsonElement?>();
        foreach (var change in allChanges)
        {
            if (!Matches(change, request.Dimensions, causeCache, warnings)) continue;
            if (!request.IncludeNoop && IsNetNoop(change)) continue;
            filtered.Add(change);
        }

        var stats = ComputeStats(filtered);
        var rawDelta = SafeDelta(store, lo, resolvedHi);
        var metrics = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            [MetricChanges] = filtered.Count,
            [MetricAdded] = stats.Added,
            [MetricRemoved] = stats.Removed,
            [MetricChanged] = stats.Changed,
            [MetricChangedKeys] = stats.ChangedKeys,
            [MetricNetNoop] = stats.NetNoop,
            [MetricNetNoopRatio] = stats.ChangedKeys == 0 ? 0d : (double)stats.NetNoop / stats.ChangedKeys,
            [MetricNonInsertOps] = stats.NonInsertOps,
            [MetricTables] = stats.Tables,
            [MetricBytes] = stats.Bytes,
            [MetricCauseCoverage] = stats.CauseCoverage,
            [MetricMaterialGaps] = materialGapCount,
            [MetricHoles] = holes,
            [MetricDuplicates] = duplicates,
            [MetricCoverageIncomplete] = coverageVerdict is CoverageVerdict.Incomplete or CoverageVerdict.Unknown ? 1d : 0d,
        };
        AddEffectMetrics(filtered, metrics);
        AddRoleMetrics(filtered, request.Declaration, metrics);

        Share.ActionLedger.Audit.AspectGainReport? gain = null;
        if (request.GainSamples is { Count: > 0 })
        {
            gain = Share.ActionLedger.Audit.AspectGainEvaluator.Aggregate(string.Empty, request.GainSamples);
            AddGainMetrics(metrics, gain);
        }

        SliceVerdict? contractVerdict = null;
        if (!string.IsNullOrWhiteSpace(request.ContractName))
        {
            if (request.Declaration is null)
            {
                contractVerdict = SliceVerdict.Undecidable(new[] { "declaration-missing" }, EmptyFacts());
            }
            else
            {
                var contract = request.Declaration.Contract(request.ContractName!);
                if (contract is null)
                {
                    contractVerdict = SliceVerdict.Undecidable(
                        new[] { "contract-missing:" + request.ContractName }, EmptyFacts());
                    warnings.Add("contract-missing:" + request.ContractName);
                }
                else
                {
                    var delta = rawDelta ?? SliceQuery.Delta(store, lo, resolvedHi);
                    contractVerdict = SliceContractEvaluator.Evaluate(
                        contract, delta, gaps, refs, request.Declaration.Tables);
                }
            }
        }

        var groupBuilders = BuildGroups(filtered, request.Dimensions, request.Declaration, warnings);
        var groupKeys = groupBuilders.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (groupKeys.Count > request.MaxGroups)
        {
            warnings.Add("groups-truncated:" + request.MaxGroups.ToString(CultureInfo.InvariantCulture));
            truncated = true;
            groupKeys = groupKeys.Take(request.MaxGroups).ToList();
        }
        var groups = new List<SliceAspectGroup>(groupKeys.Count);
        foreach (var key in groupKeys)
        {
            var groupChanges = groupBuilders[key];
            var evidence = BuildEvidence(groupChanges, Math.Max(0, request.MaxEvidence));
            groups.Add(new SliceAspectGroup(
                key,
                request.Dimensions.GroupBy.Count == 0 ? "all" : string.Join(";", request.Dimensions.GroupBy),
                ComputeStats(groupChanges),
                BuildGroupMetrics(groupChanges, evidence.Count, groupChanges.Count > request.MaxEvidence),
                evidence,
                groupChanges.Count > request.MaxEvidence));
        }

        var evidenceLimit = Math.Max(0, request.MaxEvidence);
        var verdictEvidence = BuildEvidence(filtered, evidenceLimit);
        if (filtered.Count > evidenceLimit) truncated = true;

        var verdict = BuildVerdict(
            filtered.Count,
            truncated,
            materialGapCount,
            holes,
            duplicates,
            coverageVerdict,
            rawDelta?.Granularity ?? SliceGranularity.Key,
            verdictEvidence);

        var nextCursor = truncated && groups.Count > 0
            ? groups[^1].Key
            : null;

        var facts = new SliceAspectFacts(
            Schema,
            lo,
            resolvedHi,
            new SliceGapVerdict(materialGapCount, holes, duplicates),
            coverageVerdict,
            materialGapCount,
            holes,
            duplicates,
            stats,
            metrics,
            groups,
            contractVerdict,
            gain,
            verdict,
            warnings,
            truncated,
            nextCursor,
            ComputeDigest(lo, resolvedHi, stats, metrics, groups, contractVerdict, verdict));
        return SliceAspectResult.Success(facts);
    }

    private static bool TryResolveWindow(
        SliceAspectRequest request,
        IReadOnlyList<SliceRef> refs,
        out long lo,
        out long? hi,
        out string? error)
    {
        lo = request.SeqLoExclusive ?? 0;
        hi = request.SeqHiInclusive;
        error = null;
        if (request.Refs is not { Count: > 0 }) return true;

        long min = long.MaxValue;
        long max = long.MinValue;
        foreach (var requested in request.Refs)
        {
            if (requested is null || string.IsNullOrWhiteSpace(requested.Name))
            {
                error = "ref-name-empty";
                return false;
            }
            SliceRef? match = null;
            foreach (var reference in refs)
            {
                if (!string.Equals(reference.Name, requested.Name, StringComparison.Ordinal)) continue;
                if (!string.IsNullOrWhiteSpace(requested.Scope)
                    && !string.Equals(reference.Scope, requested.Scope, StringComparison.Ordinal)) continue;
                match = reference;
                break;
            }
            if (match is null)
            {
                error = "ref-not-found:" + (requested.Scope ?? "*") + ":" + requested.Name;
                return false;
            }
            if (match.Seq < min) min = match.Seq;
            if (match.Seq > max) max = match.Seq;
        }
        if (request.SeqLoExclusive is null || min > lo) lo = min;
        if (hi is null || max < hi.Value) hi = max;
        if (hi is { } upper && upper < lo)
        {
            error = "resolved-window-invalid";
            return false;
        }
        return true;
    }

    private static List<ChangeRecord> DistinctBySeq(IReadOnlyList<ChangeRecord> sorted)
    {
        var result = new List<ChangeRecord>(sorted.Count);
        long previous = long.MinValue;
        foreach (var change in sorted)
        {
            if (change.Seq == previous) continue;
            previous = change.Seq;
            result.Add(change);
        }
        return result;
    }

    private static IReadOnlyList<GapRecord> GapsIntersecting(IReadOnlyList<GapRecord> gaps, long lo, long hi)
        => gaps.Where(g => g.SeqHi >= lo && g.SeqLo <= hi).ToList();

    private static SliceDelta? SafeDelta(ISliceReadStore store, long lo, long hi)
    {
        try { return SliceQuery.Delta(store, lo, hi); }
        catch { return null; }
    }

    private static bool Matches(
        ChangeRecord change,
        SliceAspectDimensions dimensions,
        Dictionary<long, JsonElement?> causeCache,
        List<string> warnings)
    {
        if (dimensions.Tables.Count > 0
            && !dimensions.Tables.Contains(change.Table, StringComparer.Ordinal))
            return false;
        if (dimensions.KeyPrefixes.Count > 0
            && !dimensions.KeyPrefixes.Any(prefix =>
                !string.IsNullOrEmpty(prefix) && change.Key.StartsWith(prefix, StringComparison.Ordinal)))
            return false;
        if (dimensions.Ops is { Count: > 0 } ops && !ops.Contains(change.Op)) return false;
        var causeFields = dimensions.CauseFields;
        if (causeFields is not { Count: > 0 } && dimensions.Fields is not { Count: > 0 })
            return true;
        var root = ParseCause(change, causeCache, warnings);
        if (causeFields is not null)
        {
            foreach (var pair in causeFields)
            {
                if (pair.Value is not { Count: > 0 }) continue;
                var value = root is { ValueKind: JsonValueKind.Object } obj &&
                            TryGetCauseValue(obj, pair.Key, out var found)
                    ? found
                    : null;
                if (value is null || !pair.Value.Contains(value, StringComparer.Ordinal)) return false;
            }
        }
        if (dimensions.Fields is { Count: > 0 } fields)
        {
            foreach (var field in fields)
            {
                if (field is null || field.Values is not { Count: > 0 }) continue;
                var comparer = field.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                var matched = false;
                if (root is { ValueKind: JsonValueKind.Object } fieldObj)
                {
                    foreach (var key in field.CauseKeys)
                    {
                        if (string.IsNullOrWhiteSpace(key)) continue;
                        if (!TryGetCauseValue(fieldObj, key, out var value)) continue;
                        if (value is not null && field.Values.Contains(value, comparer))
                        {
                            matched = true;
                            break;
                        }
                    }
                }
                if (!matched && !string.IsNullOrWhiteSpace(field.Coordinate))
                {
                    var coordinateValue = CoordinateValue(change.Coordinates, field.Coordinate!);
                    matched = coordinateValue is not null && field.Values.Contains(coordinateValue, comparer);
                }
                if (!matched) return false;
            }
        }
        return true;
    }

    private static string? CoordinateValue(SliceCoordinates? coordinates, string coordinate)
    {
        if (coordinates is null) return null;
        if (coordinate.Equals("scopeId", StringComparison.OrdinalIgnoreCase)) return coordinates.ScopeId;
        if (coordinate.Equals("segmentId", StringComparison.OrdinalIgnoreCase)) return coordinates.SegmentId;
        if (coordinate.Equals("ordinal", StringComparison.OrdinalIgnoreCase))
            return coordinates.Ordinal?.ToString(CultureInfo.InvariantCulture);
        if (coordinate.Equals("actorId", StringComparison.OrdinalIgnoreCase)) return coordinates.ActorId;
        return null;
    }

    private static void AddRoleMetrics(
        IReadOnlyList<ChangeRecord> changes,
        SliceAuditDeclaration? declaration,
        Dictionary<string, double> metrics)
    {
        if (declaration is null) return;
        var truth = 0;
        var projection = 0;
        foreach (var change in changes)
        {
            switch (declaration.PolicyFor(change.Table).Role)
            {
                case SliceTableRole.Truth: truth++; break;
                case SliceTableRole.Projection: projection++; break;
            }
        }
        metrics[MetricTruthChanges] = truth;
        metrics[MetricProjectionChanges] = projection;
    }

    private static JsonElement? ParseCause(
        ChangeRecord change,
        Dictionary<long, JsonElement?> cache,
        List<string> warnings)
    {
        if (cache.TryGetValue(change.Seq, out var cached)) return cached;
        JsonElement? result = null;
        if (!string.IsNullOrWhiteSpace(change.CauseJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(change.CauseJson!);
                result = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                warnings.Add("cause-unparseable:" + change.Seq.ToString(CultureInfo.InvariantCulture));
            }
        }
        cache[change.Seq] = result;
        return result;
    }

    private static string? CauseValue(JsonElement node)
        => node.ValueKind switch
        {
            JsonValueKind.String => node.GetString(),
            JsonValueKind.Number => node.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };

    private static bool TryGetCauseValue(JsonElement root, string field, out string? value)
    {
        value = null;
        if (root.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(field)) return false;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, field, StringComparison.OrdinalIgnoreCase)) continue;
            var direct = CauseValue(property.Value);
            if (direct is not null)
            {
                value = direct;
                return true;
            }
        }
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object) continue;
            if (TryGetCauseValue(property.Value, field, out value)) return true;
        }
        return false;
    }

    private static Dictionary<string, List<ChangeRecord>> BuildGroups(
        IReadOnlyList<ChangeRecord> changes,
        SliceAspectDimensions dimensions,
        SliceAuditDeclaration? declaration,
        List<string> warnings)
    {
        var groups = new Dictionary<string, List<ChangeRecord>>(StringComparer.Ordinal);
        if (dimensions.GroupBy.Count == 0)
        {
            groups["all"] = changes.ToList();
            return groups;
        }
        var causeCache = new Dictionary<long, JsonElement?>();
        foreach (var change in changes)
        {
            var parts = new List<string>(dimensions.GroupBy.Count);
            foreach (var rawDimension in dimensions.GroupBy)
            {
                var dimension = (rawDimension ?? string.Empty).Trim();
                string value;
                if (dimension.Equals("table", StringComparison.OrdinalIgnoreCase)) value = change.Table;
                else if (dimension.Equals("op", StringComparison.OrdinalIgnoreCase)) value = change.Op.ToString();
                else if (dimension.Equals("kind", StringComparison.OrdinalIgnoreCase)) value = ChangeKindOf(change).ToString();
                else if (dimension.Equals("role", StringComparison.OrdinalIgnoreCase))
                    value = declaration is null ? "(unknown)" : declaration.PolicyFor(change.Table).Role.ToString();
                else if (dimension.StartsWith("coordinate.", StringComparison.OrdinalIgnoreCase))
                {
                    var property = dimension.Substring("coordinate.".Length);
                    value = CoordinateValue(change.Coordinates, property) ?? "(none)";
                }
                else if (dimension.StartsWith("cause.", StringComparison.OrdinalIgnoreCase))
                {
                    var aliases = dimension.Substring("cause.".Length)
                        .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var root = ParseCause(change, causeCache, warnings);
                    string? found = null;
                    if (root is { ValueKind: JsonValueKind.Object } obj)
                    {
                        foreach (var alias in aliases)
                        {
                            if (TryGetCauseValue(obj, alias, out var fieldValue))
                            {
                                found = fieldValue;
                                break;
                            }
                        }
                    }
                    value = found ?? "(none)";
                }
                else
                {
                    warnings.Add("unknown-groupby:" + dimension);
                    value = "(unknown)";
                }
                parts.Add(dimension + "=" + value);
            }
            var key = string.Join(";", parts);
            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<ChangeRecord>();
                groups[key] = list;
            }
            list.Add(change);
        }
        return groups;
    }

    private static SliceAspectDeltaStats ComputeStats(IReadOnlyList<ChangeRecord> changes)
    {
        var added = 0;
        var removed = 0;
        var changed = 0;
        var netNoop = 0;
        var nonInsert = 0;
        var tables = new HashSet<string>(StringComparer.Ordinal);
        var writers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            tables.Add(change.Table);
            if (change.Op != ChangeOp.Insert) nonInsert++;
            if (!string.IsNullOrWhiteSpace(change.Coordinates?.SegmentId))
                writers.Add(change.Coordinates!.SegmentId!);
        }
        foreach (var group in changes.GroupBy(static c => (c.Table, c.Key)))
        {
            var ordered = group.OrderBy(static c => c.Seq).ToList();
            var before = ordered[0].Prev;
            var after = ordered[^1].Next;
            var kind = ChangeKindOf(before, after);
            switch (kind)
            {
                case ChangeKind.Added: added++; break;
                case ChangeKind.Removed: removed++; break;
                default: changed++; break;
            }
            if (kind == ChangeKind.Changed && before == after) netNoop++;
        }
        return new SliceAspectDeltaStats(
            changes.Count,
            added,
            removed,
            changed,
            added + removed + changed,
            netNoop,
            tables.Count,
            nonInsert,
            SliceIntegrity.CauseCoverage(changes),
            changes.Sum(static c => c.Bytes),
            writers.Count);
    }

    private static ChangeKind ChangeKindOf(ChangeRecord change)
        => ChangeKindOf(change.Prev, change.Next);

    private static ChangeKind ChangeKindOf(ContentId? before, ContentId? after)
        => (before, after) switch
        {
            (null, not null) => ChangeKind.Added,
            (not null, null) => ChangeKind.Removed,
            _ => ChangeKind.Changed,
        };

    private static bool IsNetNoop(ChangeRecord change)
    {
        var kind = ChangeKindOf(change);
        return kind == ChangeKind.Changed && change.Prev == change.Next;
    }

    private static void AddEffectMetrics(IReadOnlyList<ChangeRecord> changes, Dictionary<string, double> metrics)
    {
        var applied = 0;
        var rejected = 0;
        var notFound = 0;
        var undecidable = 0;
        foreach (var change in changes)
        {
            var snapshot = SliceEffectQuery.Parse(change);
            if (!snapshot.Decidable || snapshot.Effect is null)
            {
                undecidable++;
                continue;
            }
            switch (snapshot.Effect.Outcome)
            {
                case Share.CommitKernel.KeyEffectOutcome.Applied: applied++; break;
                case Share.CommitKernel.KeyEffectOutcome.Rejected: rejected++; break;
                case Share.CommitKernel.KeyEffectOutcome.NotFound: notFound++; break;
                default: undecidable++; break;
            }
        }
        metrics[MetricEffectsApplied] = applied;
        metrics[MetricEffectsRejected] = rejected;
        metrics[MetricEffectsNotFound] = notFound;
        metrics[MetricEffectsUndecidable] = undecidable;
    }

    private static void AddGainMetrics(
        Dictionary<string, double> metrics,
        Share.ActionLedger.Audit.AspectGainReport gain)
    {
        if (gain.Memory is { } memory) metrics[MetricAspectGainMemory] = memory;
        if (gain.Tool is { } tool) metrics[MetricAspectGainTool] = tool;
        if (gain.ControlFlow is { } control) metrics[MetricAspectGainControl] = control;
        if (gain.Framework is { } framework) metrics[MetricAspectGainFramework] = framework;
        var values = new[] { gain.Memory, gain.Tool, gain.ControlFlow }
            .Where(static v => v.HasValue).Select(static v => v!.Value).ToArray();
        if (values.Length > 0) metrics[MetricAspectGainMin] = values.Min();
        metrics[MetricAspectGainSuspicious] = gain.Suspicious.Count;
    }

    private static IReadOnlyList<SliceAspectEvidence> BuildEvidence(
        IReadOnlyList<ChangeRecord> changes,
        int max)
    {
        var result = new List<SliceAspectEvidence>(Math.Min(max, changes.Count));
        for (var i = 0; i < changes.Count && i < max; i++)
        {
            var change = changes[i];
            result.Add(new SliceAspectEvidence(
                change.Table,
                change.Key,
                change.Seq,
                change.CommitId,
                change.Prev?.Hash,
                change.Next?.Hash,
                change.Next?.Hash ?? change.Prev?.Hash));
        }
        return result;
    }

    private static IReadOnlyList<SliceAspectMetric> BuildGroupMetrics(
        IReadOnlyList<ChangeRecord> changes,
        int evidenceCount,
        bool truncated)
    {
        var stats = ComputeStats(changes);
        var metrics = new List<SliceAspectMetric>
        {
            new(MetricChanges, stats.Changes),
            new(MetricAdded, stats.Added),
            new(MetricRemoved, stats.Removed),
            new(MetricChanged, stats.Changed),
            new(MetricChangedKeys, stats.ChangedKeys),
            new(MetricNetNoop, stats.NetNoop),
            new(MetricCauseCoverage, stats.CauseCoverage),
            new(MetricBytes, stats.Bytes, "bytes"),
        };
        if (truncated) metrics.Add(new SliceAspectMetric("evidence_truncated", 1, null, "max-evidence"));
        return metrics;
    }

    private static SliceAspectVerdict BuildVerdict(
        int filteredCount,
        bool truncated,
        int materialGaps,
        int holes,
        int duplicates,
        CoverageVerdict coverage,
        SliceGranularity granularity,
        IReadOnlyList<SliceAspectEvidence> evidence)
    {
        var reasons = new List<string>();
        if (materialGaps > 0) reasons.Add("material-gap:" + materialGaps.ToString(CultureInfo.InvariantCulture));
        if (holes > 0) reasons.Add("holes:" + holes.ToString(CultureInfo.InvariantCulture));
        if (duplicates > 0) reasons.Add("duplicates:" + duplicates.ToString(CultureInfo.InvariantCulture));
        if (reasons.Count > 0)
        {
            var state = filteredCount > 0 ? SliceAspectDecidability.Partial : SliceAspectDecidability.Undecidable;
            return new SliceAspectVerdict(state, string.Join(";", reasons), granularity, evidence);
        }
        var coverageReason = coverage switch
        {
            CoverageVerdict.Incomplete => "coverage:incomplete",
            CoverageVerdict.Unknown => "coverage:unknown",
            _ => null,
        };
        if (coverageReason is not null)
            return new SliceAspectVerdict(SliceAspectDecidability.Partial, coverageReason, granularity, evidence);
        if (truncated)
            return new SliceAspectVerdict(SliceAspectDecidability.Partial, "truncated", granularity, evidence);
        return new SliceAspectVerdict(SliceAspectDecidability.Decidable, null, granularity, evidence);
    }

    private static IReadOnlyDictionary<string, object?> EmptyFacts()
        => new Dictionary<string, object?>(StringComparer.Ordinal);

    private static string ComputeDigest(
        long lo,
        long hi,
        SliceAspectDeltaStats stats,
        IReadOnlyDictionary<string, double> metrics,
        IReadOnlyList<SliceAspectGroup> groups,
        SliceVerdict? contractVerdict,
        SliceAspectVerdict verdict)
    {
        var builder = new List<string>
        {
            lo.ToString(CultureInfo.InvariantCulture) + "-" + hi.ToString(CultureInfo.InvariantCulture),
            $"stats:{stats.Changes}:{stats.Added}:{stats.Removed}:{stats.Changed}:{stats.NetNoop}:{stats.Tables}",
            "verdict:" + verdict.Decidability + ":" + (verdict.Reason ?? string.Empty),
        };
        foreach (var pair in metrics.OrderBy(static p => p.Key, StringComparer.Ordinal))
            builder.Add("m:" + pair.Key + "=" + pair.Value.ToString("R", CultureInfo.InvariantCulture));
        foreach (var group in groups.OrderBy(static g => g.Key, StringComparer.Ordinal))
            builder.Add("g:" + group.Key + "=" + group.Stats.ChangedKeys + "/" + group.Stats.NetNoop + "/" + group.Evidence.Count);
        if (contractVerdict is not null)
            builder.Add("contract:" + contractVerdict.State + ":" + string.Join(",", contractVerdict.Violations));
        return SliceIntegrity.Digest(builder).Hash;
    }
}
