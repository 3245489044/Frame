using System;
using System.Globalization;

namespace Modules.Frameworks.BaseContextKernel.Reuse;

/// <summary>输出复用身份输入：调用方负责 prompt 文本归一化，本内核只负责规范化策略串与摘要拼接。</summary>
public sealed record OutputIdentityInput(
    string? PromptText,
    string? Backend,
    string? Agent,
    string? Ownership,
    string? Allow,
    string? Deny,
    string? LlmRoute = "",
    string? ModuleKey = "",
    string? ModuleVersion = "",
    string? ModuleDigest = "",
    string? ContextDigest = "");

public static class OutputIdentity
{
    public static string PolicyString(OutputIdentityInput input)
    {
        var policy = $"backend={input.Backend ?? string.Empty};agent={input.Agent ?? string.Empty};ownership={input.Ownership ?? string.Empty};allow={input.Allow ?? string.Empty};deny={input.Deny ?? string.Empty}";
        if (!string.IsNullOrWhiteSpace(input.LlmRoute)) policy += $";llmRoute={input.LlmRoute}";
        if (!string.IsNullOrWhiteSpace(input.ModuleKey)) policy += $";module={input.ModuleKey}@{input.ModuleVersion}#{input.ModuleDigest}";
        if (!string.IsNullOrWhiteSpace(input.ContextDigest)) policy += $";ctx={input.ContextDigest}";
        return policy;
    }

    public static string ContentDigest(OutputIdentityInput input, Func<string, string> hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        var normalized = input.PromptText ?? string.Empty;
        return hash(normalized + "\n[reuse-identity] " + PolicyString(input));
    }

    public static string RequestDigest(string idempotencyKey, string contentDigest, Func<string, string> hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        return hash($"agent-tool-request-v2|{idempotencyKey}|{contentDigest}");
    }

    public static string SourceDigest(string taskKey, string answerDigest, string updatedAt, int rounds, Func<string, string> hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        return hash($"output-v1|{taskKey}|{answerDigest}|{updatedAt}|{rounds}");
    }
}

public sealed record OutputReuseRecord(
    string ContentDigest,
    string TaskKey,
    string Backend,
    string Agent,
    string Ownership,
    string State,
    string AnswerDigest,
    int AnswerChars,
    string AnswerText,
    bool Reusable,
    int Rounds,
    int ToolCalls,
    long? DurationMs,
    string SourceDigest,
    string SourceUpdatedAt,
    string MaterializedAt,
    long AgeSec);

public sealed record OutputReusePolicy
{
    public int MaxAgeSec { get; init; }
    public string SucceededState { get; init; } = "succeeded";
}

public sealed record OutputReuseDecision
{
    public OutputReuseRecord? Candidate { get; init; }
    public string ReasonCode { get; init; } = string.Empty;
    public bool IntegrityViolation { get; init; }
    public bool Hit => Candidate is not null;

    public static OutputReuseDecision Miss(string reasonCode, bool integrityViolation = false)
        => new() { ReasonCode = reasonCode, IntegrityViolation = integrityViolation };
}

/// <summary>输出复用纯判定内核：状态、可复用性、答案完整性、时效；不触碰存储。</summary>
public static class OutputReuseEvaluator
{
    public static OutputReuseDecision Evaluate(
        OutputReuseRecord? record,
        string? contentDigest,
        OutputReusePolicy? policy,
        DateTimeOffset now,
        Func<string, string> hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        policy ??= new OutputReusePolicy();

        if (string.IsNullOrWhiteSpace(contentDigest))
            return OutputReuseDecision.Miss("miss.no-content-digest");
        if (record is null)
            return OutputReuseDecision.Miss("miss.no-candidate");
        if (!string.Equals(record.State, policy.SucceededState, StringComparison.Ordinal))
            return OutputReuseDecision.Miss("miss.not-succeeded");
        if (!record.Reusable)
            return OutputReuseDecision.Miss("miss.not-reusable");
        if (string.IsNullOrWhiteSpace(record.AnswerText))
            return OutputReuseDecision.Miss("miss.answer-empty");
        if (!string.Equals(record.AnswerDigest, hash(record.AnswerText), StringComparison.Ordinal))
            return OutputReuseDecision.Miss("integrity.answer-digest-mismatch", integrityViolation: true);

        var ageSec = record.AgeSec;
        if (ageSec == 0 && !string.IsNullOrWhiteSpace(record.MaterializedAt) &&
            DateTimeOffset.TryParse(record.MaterializedAt, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var materialized))
        {
            ageSec = Math.Max(0, (long)(now - materialized).TotalSeconds);
        }
        if (policy.MaxAgeSec > 0 && ageSec > policy.MaxAgeSec)
            return OutputReuseDecision.Miss("miss.expired");

        return new OutputReuseDecision
        {
            ReasonCode = "hit",
            Candidate = record with { AgeSec = ageSec },
        };
    }
}
