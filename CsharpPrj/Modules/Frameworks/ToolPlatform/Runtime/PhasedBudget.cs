using System;
using System.Globalization;
using System.Linq;

namespace Modules.Frameworks.ToolPlatform;

public enum PhasedBudgetStage
{
    Explore = 0,
    Edit = 1,
    Verify = 2,
    Finalize = 3,
}

/// <summary>阶段预算裁决文案与稳定原因码：由调用方注入，框架只提供默认通用文本。</summary>
public sealed record PhasedBudgetVocabulary(
    string StopReason = "budget_soft_stop",
    string StopMessageFormat = "budget usage reached {0}% soft-stop threshold",
    string FinalizeMessage = "finalize stage: tools closed",
    string ToolBudgetReason = "tool_call_limit_exhausted",
    string ReadBudgetReason = "read_limit_exhausted",
    string ExploreDeadlineReason = "explore_deadline_exceeded",
    string HardLimitMessageFormat = "budget hard limit exhausted ({0}); tools closed",
    string RestrictReason = "budget_soft_restrict",
    string RestrictAllowedMessage = "budget reached restrict threshold; exploration disabled",
    string RestrictBlockedMessage = "budget reached restrict threshold; finalize required",
    string CompressMessageFormat = "budget usage reached {0}%; compress context");

public sealed record PhasedBudgetPolicy(
    int TimeoutSec,
    int MaxToolCalls,
    int MaxReadFiles,
    int ExploreDeadlinePct,
    int SoftCompressPct = 70,
    int SoftRestrictPct = 85,
    int SoftStopPct = 95,
    PhasedBudgetVocabulary? Vocabulary = null)
{
    public DateTime ExploreDeadlineUtc(DateTime startedAtUtc)
        => startedAtUtc.AddSeconds(Math.Max(1, TimeoutSec) * Math.Clamp(ExploreDeadlinePct, 20, 90) / 100.0);
}

public sealed record PhasedBudgetInput(
    DateTime StartedAtUtc,
    DateTime NowUtc,
    double? TokenRatio = null,
    double? CostRatio = null,
    int? ToolCalls = null,
    int? ReadFiles = null);

public sealed record PhasedBudgetDecision(
    bool Allowed,
    string Level,
    string? StopReason,
    string? Message,
    double Ratio,
    bool FinalizeRequired = false,
    bool DenyToolCalls = false)
{
    public bool SoftCancelRequested => !Allowed || Level == "stop" || Level == "restrict";
}

/// <summary>阶段预算纯策略内核：由墙钟/Token/成本比例与阶段硬上限裁决 stop/restrict/compress/none。</summary>
public static class PhasedBudgetEvaluator
{
    public static PhasedBudgetDecision Evaluate(PhasedBudgetPolicy policy, PhasedBudgetStage stage, PhasedBudgetInput input)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(input);
        var vocabulary = policy.Vocabulary ?? new PhasedBudgetVocabulary();

        var timeoutSec = Math.Max(1, policy.TimeoutSec);
        var elapsed = Math.Max(0d, (input.NowUtc - input.StartedAtUtc).TotalSeconds);
        var timeRatio = elapsed / timeoutSec;
        var ratio = new[]
        {
            timeRatio,
            input.TokenRatio ?? 0d,
            input.CostRatio ?? 0d,
        }.Max();

        var toolExceeded = stage != PhasedBudgetStage.Finalize && input.ToolCalls is int calls && calls >= policy.MaxToolCalls;
        var readExceeded = stage != PhasedBudgetStage.Finalize && input.ReadFiles is int reads && reads >= policy.MaxReadFiles;
        var exploreExpired = stage == PhasedBudgetStage.Explore && input.NowUtc >= policy.ExploreDeadlineUtc(input.StartedAtUtc);

        if (ratio * 100d >= policy.SoftStopPct)
            return new PhasedBudgetDecision(false, "stop", vocabulary.StopReason,
                Format(vocabulary.StopMessageFormat, policy.SoftStopPct), ratio,
                FinalizeRequired: true, DenyToolCalls: true);
        if (stage == PhasedBudgetStage.Finalize)
            return new PhasedBudgetDecision(true, ratio * 100d >= policy.SoftCompressPct ? "compress" : "none", null,
                vocabulary.FinalizeMessage, ratio,
                FinalizeRequired: true, DenyToolCalls: true);
        if (toolExceeded || readExceeded || exploreExpired)
        {
            var reason = toolExceeded ? vocabulary.ToolBudgetReason
                : readExceeded ? vocabulary.ReadBudgetReason
                : vocabulary.ExploreDeadlineReason;
            return new PhasedBudgetDecision(false, "restrict", reason,
                Format(vocabulary.HardLimitMessageFormat, reason), ratio,
                FinalizeRequired: true, DenyToolCalls: true);
        }
        if (ratio * 100d >= policy.SoftRestrictPct)
        {
            var allowed = stage != PhasedBudgetStage.Explore;
            return new PhasedBudgetDecision(allowed, "restrict", allowed ? null : vocabulary.RestrictReason,
                allowed ? vocabulary.RestrictAllowedMessage : vocabulary.RestrictBlockedMessage, ratio,
                FinalizeRequired: false, DenyToolCalls: true);
        }
        if (ratio * 100d >= policy.SoftCompressPct)
            return new PhasedBudgetDecision(true, "compress", null,
                Format(vocabulary.CompressMessageFormat, policy.SoftCompressPct), ratio);
        return new PhasedBudgetDecision(true, "none", null, null, ratio);
    }

    private static string Format(string format, object value)
        => string.Format(CultureInfo.InvariantCulture, format, value);
}
