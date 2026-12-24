using Plate.Distill;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>
/// 通用运行事实蒸馏：把 <see cref="RunDistillInput"/> 的文件/验证/发现/问题机械映射为基础历史条目；
/// 业务领域词表与提示词不进入内核，价值置信只来自注入的 ValueAssessor。
/// </summary>
public static class GenericRunDistillBuilder
{
    public static RunDistillResult Build(RunDistillInput input, Action<string, Exception>? onAssessmentError = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var entries = new List<BaseHistoryEntry>();
        var scopeRef = input.Scope.ToScopeRef();
        var activeStatus = input.Status is RunStatus.Succeeded or RunStatus.Partial
            ? BaseHistoryStatus.Active
            : BaseHistoryStatus.Draft;

        double ValueConfidence(AssetValueFacts facts)
        {
            if (input.ValueAssessor is null) return 0d;
            try
            {
                var assessment = input.ValueAssessor(facts);
                if (assessment is null || assessment.Class != ValueClass.Valuable) return 0d;
                return Math.Clamp(assessment.Score / 100d, 0d, 1d);
            }
            catch (Exception ex)
            {
                onAssessmentError?.Invoke(facts.AssetId ?? string.Empty, ex);
                return 0d;
            }
        }

        foreach (var file in input.Files)
        {
            var changed = file.Changed;
            var summary = (changed ? "changed file" : "known file") + " (digest=" + file.ContentDigest + ")";
            if (!string.IsNullOrWhiteSpace(file.OutlineSummary))
                summary += "; " + Bound(file.OutlineSummary!, 300);
            var entry = new BaseHistoryEntry
            {
                EntryId = StableEntryId("file", input.Scope, scopeRef, file.Path),
                Scope = scopeRef,
                TaskFamily = input.Scope.TaskFamily,
                Kind = changed ? BaseHistoryKind.ArtifactState : BaseHistoryKind.FileState,
                Title = "file:" + file.Path,
                Summary = Bound(summary, 500),
                ContentDigest = ContentDigest.ComputeUtf8("file\0" + file.Path + "\0" + file.ContentDigest).ToString(),
                SourceKind = "run",
                SourceTaskKey = input.TaskKey,
                SourceRunId = input.RunId,
                SourceRef = file.Path,
                SourceDigest = file.ContentDigest,
                Verification = "observed",
                Confidence = 0d,
                Status = activeStatus,
            };
            entries.Add(entry with
            {
                Confidence = ValueConfidence(new AssetValueFacts(
                    entry.EntryId, "file", entry.Summary, file.Path, entry.Verification,
                    Changed: changed, HasSourceDigest: !string.IsNullOrWhiteSpace(file.ContentDigest),
                    HasEvidenceRefs: true, IsDerived: false, Confidence: 0d, ReuseCount: 0)),
            });
        }

        foreach (var verification in input.Verifications)
        {
            var kind = string.IsNullOrWhiteSpace(verification.Kind) ? "verification" : verification.Kind.Trim();
            var evidence = Bound(verification.Evidence ?? string.Empty, 400);
            var digestSeed = kind + "\0" + verification.Passed + "\0" + evidence;
            var entry = new BaseHistoryEntry
            {
                EntryId = StableEntryId("verify", input.Scope, scopeRef, digestSeed),
                Scope = scopeRef,
                TaskFamily = input.Scope.TaskFamily,
                Kind = BaseHistoryKind.Verification,
                Title = "verification:" + kind,
                Summary = Bound((verification.Passed ? "passed" : "failed") + " :: " + evidence, 500),
                ContentDigest = ContentDigest.ComputeUtf8("verification\0" + digestSeed).ToString(),
                SourceKind = "run",
                SourceTaskKey = input.TaskKey,
                SourceRunId = input.RunId,
                Verification = verification.Passed ? "verified" : "failed",
                Confidence = 0d,
                Status = activeStatus,
            };
            entries.Add(entry with
            {
                Confidence = ValueConfidence(new AssetValueFacts(
                    entry.EntryId, "verification", entry.Summary, null, entry.Verification,
                    Changed: false, HasSourceDigest: false,
                    HasEvidenceRefs: !string.IsNullOrWhiteSpace(evidence), IsDerived: false,
                    Confidence: 0d, ReuseCount: 0)),
            });
        }

        foreach (var finding in input.Findings)
        {
            if (string.IsNullOrWhiteSpace(finding)) continue;
            var text = Bound(finding.Trim(), 400);
            var entry = new BaseHistoryEntry
            {
                EntryId = StableEntryId("finding", input.Scope, scopeRef, text),
                Scope = scopeRef,
                TaskFamily = input.Scope.TaskFamily,
                Kind = BaseHistoryKind.Fact,
                Title = "finding: " + Bound(text, 80),
                Summary = text,
                ContentDigest = ContentDigest.ComputeUtf8("finding\0" + text).ToString(),
                SourceKind = "run",
                SourceTaskKey = input.TaskKey,
                SourceRunId = input.RunId,
                Confidence = 0d,
                Status = activeStatus,
                Tags = new[] { "inferred" },
            };
            entries.Add(entry with
            {
                Confidence = ValueConfidence(new AssetValueFacts(
                    entry.EntryId, "finding", entry.Summary, null, "inferred",
                    Changed: false, HasSourceDigest: false, HasEvidenceRefs: true, IsDerived: false,
                    Confidence: 0d, ReuseCount: 0, Tags: entry.Tags)),
            });
        }

        foreach (var question in input.OpenQuestions)
        {
            if (string.IsNullOrWhiteSpace(question)) continue;
            var text = Bound(question.Trim(), 400);
            var entry = new BaseHistoryEntry
            {
                EntryId = StableEntryId("question", input.Scope, scopeRef, text),
                Scope = scopeRef,
                TaskFamily = input.Scope.TaskFamily,
                Kind = BaseHistoryKind.OpenIssue,
                Title = "open-issue: " + Bound(text, 80),
                Summary = text,
                ContentDigest = ContentDigest.ComputeUtf8("open-issue\0" + text).ToString(),
                SourceKind = "run",
                SourceTaskKey = input.TaskKey,
                SourceRunId = input.RunId,
                Confidence = 0d,
                Status = activeStatus,
            };
            entries.Add(entry with
            {
                Confidence = ValueConfidence(new AssetValueFacts(
                    entry.EntryId, "open-issue", entry.Summary, null, "candidate",
                    Changed: false, HasSourceDigest: false, HasEvidenceRefs: false, IsDerived: false,
                    Confidence: 0d, ReuseCount: 0)),
            });
        }

        return new RunDistillResult(entries);
    }

    private static string StableEntryId(string prefix, BaseScopeKey scope, BaseScopeRef scopeRef, string key)
    {
        var digest = ContentDigest.ComputeUtf8(prefix + "\0" + scopeRef.CanonicalKey + "\0" + scope.TaskFamily + "\0" + key);
        return "bh_" + digest.Hex[..20];
    }

    private static string Bound(string text, int max)
        => text.Length <= max ? text : text[..max];
}
