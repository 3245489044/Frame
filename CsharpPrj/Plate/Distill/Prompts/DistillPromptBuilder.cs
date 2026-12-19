using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Plate.Distill;

public interface IDistillPromptBuilder
{
    IReadOnlyList<PromptSpec> Build(
        IReadOnlyList<DistillRecord> records,
        DistillPromptContext context,
        DistillPolicy policy);
}

/// <summary>提示词渲染器：把方向/判据/词表/硬性要求/输出 schema 与记录确定性渲染为 PromptSpec（不做语义决策）。</summary>
public sealed class DistillPromptBuilder : IDistillPromptBuilder
{
    public const string DefaultModelHint = "deepseek-chat";

    public IReadOnlyList<PromptSpec> Build(
        IReadOnlyList<DistillRecord> records,
        DistillPromptContext context,
        DistillPolicy policy)
        => Build(new DistillPromptRequest(records, context, policy, context?.Rubric));

    public IReadOnlyList<PromptSpec> Build(DistillPromptRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Policy is null) throw new ArgumentNullException(nameof(request.Policy));
        if (request.Context is null) throw new ArgumentNullException(nameof(request.Context));
        if (string.IsNullOrWhiteSpace(request.Policy.PolicyVersion))
            throw new ArgumentException("distill-policy-version-empty", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Policy.Direction))
            throw new ArgumentException("distill-policy-direction-empty", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Policy.OutputSchemaJson))
            throw new ArgumentException("distill-output-schema-empty", nameof(request));

        var policy = request.Policy;
        var context = request.Context;
        var rubric = request.Rubric ?? context.Rubric;
        var promptId = string.IsNullOrWhiteSpace(policy.PromptTemplateId) ? "distill" : policy.PromptTemplateId!;
        var system = RenderSystem(policy, context, rubric);
        var user = RenderUser(request.Records ?? Array.Empty<DistillRecord>(), context);
        return new[]
        {
            new PromptSpec(
                promptId,
                policy.PolicyVersion,
                system,
                user,
                policy.OutputSchemaJson,
                string.IsNullOrWhiteSpace(policy.PromptTemplateId) ? DefaultModelHint : policy.PromptTemplateId!),
        };
    }

    private static string RenderSystem(DistillPolicy policy, DistillPromptContext context, ImprovementRubric? rubric)
    {
        var builder = new StringBuilder();
        builder.AppendLine("You are the decision engine for data distillation and value partitioning.");
        builder.AppendLine("All value, layering, consolidation, improvement and decay decisions are yours; nothing is decided by the framework.");
        builder.AppendLine("Direction:");
        builder.AppendLine(policy.Direction.Trim());
        builder.AppendLine("Layers:");
        var layers = policy.Layers ?? Array.Empty<string>();
        if (layers.Count == 0)
        {
            builder.AppendLine("- L0:Raw");
            builder.AppendLine("- L1:Normalized");
            builder.AppendLine("- L2:Fact");
            builder.AppendLine("- L3:Pattern");
            builder.AppendLine("- L4:Curated");
        }
        else
        {
            foreach (var layer in layers) builder.AppendLine("- " + layer);
        }

        builder.AppendLine("ValueTiers:");
        builder.AppendLine("- Raw / Derived / Observed / Verified / Curated");
        builder.AppendLine("ValuePolicy:");
        if (context.ValuePolicy is { } valuePolicy)
        {
            builder.AppendLine("policyVersion=" + valuePolicy.PolicyVersion);
            builder.AppendLine("promoteThreshold=" + valuePolicy.PromoteThreshold.ToString("R", CultureInfo.InvariantCulture));
            foreach (var rule in valuePolicy.Rules ?? Array.Empty<ValueRule>())
            {
                if (rule is null) continue;
                builder.AppendLine(
                    $"- kind={rule.Kind};minTier={rule.MinTier};deterministicProduct={rule.DeterministicProduct};" +
                    $"weight={rule.Weight.ToString("R", CultureInfo.InvariantCulture)};requireSourceDigest={rule.RequireSourceDigest};" +
                    $"requireEvidenceRefs={rule.RequireEvidenceRefs};requireVerificationWhenChanged={rule.RequireVerificationWhenChanged};" +
                    $"minConfidence={rule.MinConfidence.ToString("R", CultureInfo.InvariantCulture)};minSubstantiveChars={rule.MinSubstantiveChars};" +
                    $"defaultDecayStage={rule.DefaultDecayStage};days={rule.Retention?.Days};maxCount={rule.Retention?.MaxCount};rounds={rule.Retention?.Rounds}");
            }
        }
        else
        {
            builder.AppendLine("(no value rules provided; follow the hard requirements and output schema)");
        }

        if (context.DecayPolicy is { } decayPolicy)
        {
            builder.AppendLine("DecayPolicy:");
            builder.AppendLine(DecayPolicyEvaluator.RenderDirection(decayPolicy));
        }

        if (rubric is not null)
        {
            builder.AppendLine("ImprovementRubric:");
            builder.AppendLine("policyVersion=" + rubric.PolicyVersion);
            builder.AppendLine("gates:");
            foreach (var gate in rubric.Gates ?? Array.Empty<string>()) builder.AppendLine("- " + gate);
            builder.AppendLine("dimensions:");
            foreach (var pair in (rubric.Dimensions ?? new Dictionary<string, string>())
                         .OrderBy(p => p.Key, StringComparer.Ordinal))
                builder.AppendLine($"- {pair.Key}: {pair.Value}");
        }

        builder.AppendLine("Hard requirements:");
        builder.AppendLine("- Missing SourceDigest or source reference must not be assessed as Verified or Curated.");
        builder.AppendLine("- If Verification is not verified and Changed is true, do not promote.");
        builder.AppendLine("- Empty EvidenceRefs must not pass; require references or discard.");
        builder.AppendLine("- Derived relations must be Derived only and must not enter the long-term fact pool.");
        builder.AppendLine("- Non-substantive/placeholder content must be Discarded or kept Raw.");
        builder.AppendLine("- Every decision must include Reason, Reasons and EvidenceRefs; missing fields must be rejected by the contract.");
        builder.AppendLine("Respond with a JSON object matching this output schema:");
        builder.AppendLine(policy.OutputSchemaJson.Trim());
        return builder.ToString().TrimEnd();
    }

    private static string RenderUser(IReadOnlyList<DistillRecord> records, DistillPromptContext context)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Context:");
        builder.AppendLine("isFresh=" + (context.IsFresh ? "true" : "false"));
        builder.AppendLine("hasSourceDigest=" + (context.HasSourceDigest ? "true" : "false"));
        builder.AppendLine("reuseCount=" + context.ReuseCount.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine("successDelta=" + context.SuccessDelta.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine("failureDelta=" + context.FailureDelta.ToString(CultureInfo.InvariantCulture));
        if (context.ExtraSignals is { Count: > 0 })
        {
            foreach (var pair in context.ExtraSignals.OrderBy(p => p.Key, StringComparer.Ordinal))
                builder.AppendLine($"signal.{pair.Key}={pair.Value}");
        }
        builder.AppendLine("Records:");
        foreach (var record in records)
        {
            if (record is null) continue;
            builder.AppendLine(RenderRecord(record));
        }
        return builder.ToString().TrimEnd();
    }

    private static string RenderRecord(DistillRecord record)
    {
        var attributes = record.Attributes is { Count: > 0 }
            ? string.Join(",", record.Attributes.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => p.Key + "=" + JsonSerializer.Serialize(p.Value)))
            : "";
        return "- recordId=" + JsonSerializer.Serialize(record.RecordId) +
               ";kind=" + JsonSerializer.Serialize(record.Kind) +
               ";sourceKind=" + JsonSerializer.Serialize(record.SourceKind ?? string.Empty) +
               ";sourceRef=" + JsonSerializer.Serialize(record.SourceRef ?? string.Empty) +
               ";contentDigest=" + JsonSerializer.Serialize(record.ContentDigest ?? string.Empty) +
               ";sourceDigest=" + JsonSerializer.Serialize(record.SourceDigest ?? string.Empty) +
               ";path=" + JsonSerializer.Serialize(record.Path ?? string.Empty) +
               ";range=" + JsonSerializer.Serialize(record.Range ?? string.Empty) +
               ";summary=" + JsonSerializer.Serialize(record.Summary ?? string.Empty) +
               ";tokenEstimate=" + record.TokenEstimate.ToString(CultureInfo.InvariantCulture) +
               ";confidence=" + record.Confidence.ToString("R", CultureInfo.InvariantCulture) +
               ";verification=" + JsonSerializer.Serialize(record.Verification ?? string.Empty) +
               ";changed=" + (record.Changed ? "true" : "false") +
               ";evidenceRefs=" + JsonSerializer.Serialize(record.EvidenceRefs ?? Array.Empty<string>()) +
               ";tags=" + JsonSerializer.Serialize(record.Tags ?? Array.Empty<string>()) +
               ";observedAtUtc=" + JsonSerializer.Serialize(record.ObservedAtUtc?.ToString("o", CultureInfo.InvariantCulture) ?? string.Empty) +
               ";contentSource=" + JsonSerializer.Serialize(record.ContentSource ?? string.Empty) +
               ";contentTruncated=" + (record.ContentTruncated ? "true" : "false") +
               (string.IsNullOrWhiteSpace(record.Content) ? string.Empty : ";content=" + JsonSerializer.Serialize(record.Content)) +
               ";attributes={" + attributes + "}";
    }
}
