using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Modules.Frameworks.BaseContextKernel.Query;

public sealed record RunToolFact(string Tool, int Spans, long WallMs, int Success, int Failure);

public sealed record RunQueryFact(
    string TaskKey,
    string? State,
    string? TaskStatus,
    string? Backend,
    string? Ownership,
    string? Agent,
    bool Attributed,
    string TaskClass,
    string ClassReason,
    int Rounds,
    int DuplicateFrames,
    int ToolCalls,
    long ToolWallMs,
    long ToolOk,
    long ToolFailed,
    long? DurationMs,
    string? DurationSource,
    long MaxFrameGapMs,
    int AnswerChars,
    bool Orphaned,
    string? UpdatedAt,
    IReadOnlyList<RunToolFact> Tools);

public sealed record RunQueryBatch(int Limit, IReadOnlyList<RunQueryFact> Facts);

public sealed class RunStatsTotals
{
    public long Runs { get; set; }
    public long Succeeded { get; set; }
    public long Failed { get; set; }
    public long Canceled { get; set; }
    public long Running { get; set; }
    public long Queued { get; set; }
    public long Accepted { get; set; }
    public long Attributed { get; set; }
    public long Unattributed { get; set; }
    public long ToolCalls { get; set; }
    public long ToolWallMs { get; set; }
    public long ToolOk { get; set; }
    public long ToolFailed { get; set; }
    public long AvgDurationMs { get; set; }
    public long MedianDurationMs { get; set; }
    public long P95DurationMs { get; set; }
    public int DurationSamples { get; set; }
    public long AvgDurationMsExSuspended { get; set; }
    public long MedianDurationMsExSuspended { get; set; }
    public long P95DurationMsExSuspended { get; set; }
    public int DurationSamplesExSuspended { get; set; }
    public int TerminalDurationSamples { get; set; }
    public long TerminalAvgDurationMs { get; set; }
    public long TerminalMedianDurationMs { get; set; }
    public long TerminalP95DurationMs { get; set; }
    public int ProcSuspendedSamples { get; set; }
    public int RunDurationSamples { get; set; }
    public int RetainedDurationSamples { get; set; }
    public int TaskDurationSamples { get; set; }
    public int RerunRuns { get; set; }
    public int SuspendedRuns { get; set; }
    public int StaleQueued { get; set; }
    public long MedianProcDurationMs { get; set; }
    public long P95ProcDurationMs { get; set; }
}

public sealed record RunBackendStats(string Backend, int Runs, int Succeeded, int Failed, long ToolCalls, long ToolWallMs);

public sealed record RunToolStats(string Tool, int Spans, long WallMs, int Success, int Failure);

public sealed record RunStatsResult(
    RunStatsTotals Totals,
    IReadOnlyList<RunBackendStats> ByBackend,
    IReadOnlyList<RunToolStats> Tools);

public sealed record RouteBasis(
    string Backend,
    int Runs,
    int Succeeded,
    int Failed,
    double SuccessRate,
    int DurationSamples,
    long? MedianDurationMs,
    long ToolCalls,
    long ToolWallMs,
    bool Eligible);

public sealed record RouteRecommendation(
    string TaskClass,
    int SampleCount,
    int MinSamples,
    string? Recommended,
    string Reason,
    IReadOnlyList<RouteBasis> Basis);

public sealed record RunRouteResult(int MinSamples, IReadOnlyList<RouteRecommendation> Recommendations);

/// <summary>运行读模型通用聚合内核：状态计数、时长分位、后端/工具聚合、路由建议；不含存储与宿主字段名。</summary>
public static class RunReadModelQuery
{
    public const long DefaultSuspendedThresholdMs = 300000;

    public static RunStatsResult ComputeStats(
        RunQueryBatch batch,
        DateTimeOffset now,
        long suspendedThresholdMs = DefaultSuspendedThresholdMs,
        int staleQueuedHours = 24)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var facts = batch.Facts;
        var toolAgg = new Dictionary<string, MutableTool>(StringComparer.Ordinal);
        var toolOrder = new List<string>();
        var backendMap = new Dictionary<string, MutableBackend>(StringComparer.Ordinal);
        var backendOrder = new List<string>();
        var totals = new RunStatsTotals();
        long totalDurationMs = 0;

        foreach (var fact in facts)
        {
            totals.Runs++;
            switch (fact.State)
            {
                case "succeeded": totals.Succeeded++; break;
                case "failed": totals.Failed++; break;
                case "canceled": totals.Canceled++; break;
                case "running": totals.Running++; break;
                case "queued": totals.Queued++; break;
                case "accepted": totals.Accepted++; break;
            }
            if (fact.Attributed) totals.Attributed++; else totals.Unattributed++;
            var backendKey = string.IsNullOrWhiteSpace(fact.Backend) ? "(unknown)" : fact.Backend!;
            if (!backendMap.TryGetValue(backendKey, out var bg))
            {
                bg = new MutableBackend(backendKey);
                backendMap[backendKey] = bg;
                backendOrder.Add(backendKey);
            }
            bg.Runs++;
            if (fact.State == "succeeded") bg.Succeeded++;
            else if (fact.State == "failed") bg.Failed++;
            bg.ToolCalls += fact.ToolCalls;
            bg.ToolWallMs += fact.ToolWallMs;
            totals.ToolCalls += fact.ToolCalls;
            totals.ToolWallMs += fact.ToolWallMs;
            totals.ToolOk += fact.ToolOk;
            totals.ToolFailed += fact.ToolFailed;
            if (fact.DurationMs.HasValue) totalDurationMs += fact.DurationMs.Value;

            foreach (var tool in fact.Tools)
            {
                if (!toolAgg.TryGetValue(tool.Tool, out var agg))
                {
                    agg = new MutableTool(tool.Tool);
                    toolAgg[tool.Tool] = agg;
                    toolOrder.Add(tool.Tool);
                }
                agg.Spans += tool.Spans;
                agg.WallMs += tool.WallMs;
                agg.Success += tool.Success;
                agg.Failure += tool.Failure;
            }
        }

        var durations = facts.Where(f => f.DurationMs.HasValue).Select(f => f.DurationMs!.Value).OrderBy(v => v).ToList();
        var durationsExSuspended = facts.Where(f => f.DurationMs.HasValue && f.MaxFrameGapMs < suspendedThresholdMs)
            .Select(f => f.DurationMs!.Value).OrderBy(v => v).ToList();
        var procDurations = facts.Where(f => f.DurationSource is "proc" or "retained" && f.MaxFrameGapMs < suspendedThresholdMs)
            .Select(f => f.DurationMs ?? 0).OrderBy(v => v).ToList();
        var procSuspendedSamples = facts.Count(f => f.DurationSource is "proc" or "retained" && f.MaxFrameGapMs >= suspendedThresholdMs);
        var terminalDurations = facts.Where(f =>
                f.State is "succeeded" or "failed" or "canceled" && f.DurationMs.HasValue && f.MaxFrameGapMs < suspendedThresholdMs)
            .Select(f => f.DurationMs!.Value).OrderBy(v => v).ToList();
        var retainedSamples = facts.Count(f => f.DurationSource == "retained");
        totals.RerunRuns = facts.Count(f => f.DuplicateFrames > 0);
        totals.SuspendedRuns = facts.Count(f => f.MaxFrameGapMs >= suspendedThresholdMs);
        totals.StaleQueued = facts.Count(f =>
            f.State == "queued" && !string.IsNullOrWhiteSpace(f.UpdatedAt) &&
            DateTimeOffset.TryParse(f.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var updated) &&
            (now - updated).TotalHours >= staleQueuedHours);

        totals.AvgDurationMs = durations.Count > 0 ? Convert.ToInt64((double)totalDurationMs / durations.Count) : 0;
        totals.MedianDurationMs = durations.Count > 0 ? durations[(durations.Count - 1) / 2] : 0;
        totals.P95DurationMs = durations.Count > 0 ? durations[P95Index(durations.Count)] : 0;
        totals.DurationSamples = durations.Count;
        totals.AvgDurationMsExSuspended = durationsExSuspended.Count > 0
            ? Convert.ToInt64((double)durationsExSuspended.Sum() / durationsExSuspended.Count) : 0;
        totals.MedianDurationMsExSuspended = durationsExSuspended.Count > 0
            ? durationsExSuspended[(durationsExSuspended.Count - 1) / 2] : 0;
        totals.P95DurationMsExSuspended = durationsExSuspended.Count > 0
            ? durationsExSuspended[P95Index(durationsExSuspended.Count)] : 0;
        totals.DurationSamplesExSuspended = durationsExSuspended.Count;
        totals.TerminalDurationSamples = terminalDurations.Count;
        totals.TerminalAvgDurationMs = terminalDurations.Count > 0
            ? Convert.ToInt64((double)terminalDurations.Sum() / terminalDurations.Count) : 0;
        totals.TerminalMedianDurationMs = terminalDurations.Count > 0
            ? terminalDurations[(terminalDurations.Count - 1) / 2] : 0;
        totals.TerminalP95DurationMs = terminalDurations.Count > 0
            ? terminalDurations[P95Index(terminalDurations.Count)] : 0;
        totals.ProcSuspendedSamples = procSuspendedSamples;
        totals.RunDurationSamples = procDurations.Count;
        totals.RetainedDurationSamples = retainedSamples;
        totals.TaskDurationSamples = durations.Count - procDurations.Count;
        totals.MedianProcDurationMs = procDurations.Count > 0 ? procDurations[(procDurations.Count - 1) / 2] : 0;
        totals.P95ProcDurationMs = procDurations.Count > 0 ? procDurations[P95Index(procDurations.Count)] : 0;

        var byBackend = backendOrder
            .OrderByDescending(k => backendMap[k].Runs)
            .Select(k =>
            {
                var bg = backendMap[k];
                return new RunBackendStats(bg.Backend, bg.Runs, bg.Succeeded, bg.Failed, bg.ToolCalls, bg.ToolWallMs);
            })
            .ToList();
        var tools = toolOrder
            .OrderByDescending(k => toolAgg[k].WallMs)
            .Select(k =>
            {
                var agg = toolAgg[k];
                return new RunToolStats(agg.Tool, agg.Spans, agg.WallMs, agg.Success, agg.Failure);
            })
            .ToList();
        return new RunStatsResult(totals, byBackend, tools);
    }

    public static RunRouteResult ComputeRoute(RunQueryBatch batch, string? requestedTaskClass, int minSamples)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var facts = batch.Facts;
        var min = minSamples > 0 ? minSamples : 3;
        var classes = !string.IsNullOrWhiteSpace(requestedTaskClass)
            ? new List<string> { requestedTaskClass! }
            : facts.Select(f => f.TaskClass)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal)
                .ToList();

        var recommendations = new List<RouteRecommendation>();
        foreach (var cls in classes)
        {
            var subset = facts.Where(f => f.TaskClass == cls).ToList();
            var byBackend = new Dictionary<string, MutableRouteBackend>(StringComparer.Ordinal);
            var backendOrder = new List<string>();
            foreach (var fact in subset)
            {
                var backendName = string.IsNullOrWhiteSpace(fact.Backend) ? "(unknown)" : fact.Backend!;
                if (!byBackend.TryGetValue(backendName, out var entry))
                {
                    entry = new MutableRouteBackend(backendName);
                    byBackend[backendName] = entry;
                    backendOrder.Add(backendName);
                }
                entry.Runs++;
                if (fact.State == "succeeded") entry.Succeeded++;
                else if (fact.State == "failed") entry.Failed++;
                entry.ToolCalls += fact.ToolCalls;
                entry.ToolWallMs += fact.ToolWallMs;
                if (fact.DurationSource is "proc" or "retained" && fact.DurationMs.HasValue)
                    entry.Durations.Add(fact.DurationMs.Value);
            }

            var basis = new List<RouteBasis>();
            foreach (var name in backendOrder)
            {
                var entry = byBackend[name];
                var rate = entry.Runs > 0 ? Math.Round((double)entry.Succeeded / entry.Runs, 4) : 0.0;
                long? median = entry.Durations.Count > 0 ? MedianLong(entry.Durations) : null;
                var eligible = entry.Runs >= min && entry.Backend != "(unknown)";
                basis.Add(new RouteBasis(entry.Backend, entry.Runs, entry.Succeeded, entry.Failed, rate,
                    entry.Durations.Count, median, entry.ToolCalls, entry.ToolWallMs, eligible));
            }

            var eligibleItems = basis.Where(b => b.Runs >= min && b.Backend != "(unknown)").ToList();
            string? recommended = null;
            var reason = "insufficient-samples";
            if (eligibleItems.Count > 0)
            {
                var best = eligibleItems
                    .OrderByDescending(b => b.SuccessRate)
                    .ThenBy(b => b.MedianDurationMs ?? long.MaxValue)
                    .ThenByDescending(b => b.Runs)
                    .First();
                recommended = best.Backend;
                reason = "max-success-rate-then-min-median";
            }
            recommendations.Add(new RouteRecommendation(cls, subset.Count, min, recommended, reason, basis));
        }

        return new RunRouteResult(min, recommendations);
    }

    public static int P95Index(int count)
        => Math.Min(count - 1, (int)Math.Ceiling(count * 0.95) - 1);

    public static long MedianLong(List<long> values)
    {
        if (values.Count == 0) return 0;
        var arr = values.OrderBy(v => v).ToList();
        var mid = (int)Math.Floor((arr.Count - 1) / 2.0);
        if (arr.Count % 2 == 1) return arr[mid];
        return Convert.ToInt64(((double)arr[mid] + arr[mid + 1]) / 2);
    }

    private sealed class MutableBackend
    {
        public MutableBackend(string backend) => Backend = backend;
        public string Backend { get; }
        public int Runs { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public long ToolCalls { get; set; }
        public long ToolWallMs { get; set; }
    }

    private sealed class MutableTool
    {
        public MutableTool(string tool) => Tool = tool;
        public string Tool { get; }
        public int Spans { get; set; }
        public long WallMs { get; set; }
        public int Success { get; set; }
        public int Failure { get; set; }
    }

    private sealed class MutableRouteBackend
    {
        public MutableRouteBackend(string backend) => Backend = backend;
        public string Backend { get; }
        public int Runs { get; set; }
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public long ToolCalls { get; set; }
        public long ToolWallMs { get; set; }
        public List<long> Durations { get; } = new();
    }
}
