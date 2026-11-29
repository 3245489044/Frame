namespace Modules.Frameworks.ContextPlane;

/// <summary>胶囊准入结果（拒绝码 = <c>capsule-rejected:&lt;rule&gt;</c>）。</summary>
public sealed record CapsuleAdmissionResult(bool Ok, string? Rejection, IReadOnlyList<string> Details)
{
    public const string RejectedPrefix = "capsule-rejected:";

    public static CapsuleAdmissionResult Pass()
        => new(true, null, Array.Empty<string>());

    public static CapsuleAdmissionResult Reject(string rule, params string[] details)
        => new(false, RejectedPrefix + rule, details);
}

/// <summary>
/// 传递准入五条（全部为结构判据）：类别 / 引用完整 / 预算 / 血缘无环 / 丢弃可见；另加阶段转移合法。
/// <para>任一不满足 ⇒ 拒绝传递，下一节点不得启动（禁回落默认、禁跳过）。</para>
/// </summary>
public static class CapsuleAdmission
{
    public static CapsuleAdmissionResult Admit(
        ContextCapsuleV1 capsule,
        FieldClassifier classifier,
        IReferenceResolver resolver,
        IReadOnlyDictionary<string, string?> parentOf,
        StagePolicy stagePolicy)
    {
        ArgumentNullException.ThrowIfNull(capsule);
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(parentOf);
        ArgumentNullException.ThrowIfNull(stagePolicy);

        // 0. 阶段转移（声明面，deny-by-default）
        if (!stagePolicy.Allows(capsule.FromStage, capsule.ToStage))
        {
            return CapsuleAdmissionResult.Reject("stage", $"{capsule.FromStage}->{capsule.ToStage}");
        }

        // 1. 类别准入
        foreach (var entry in capsule.Entries)
        {
            var syntheticKey = "context-capsule-v1.entries." + entry.Class.ToLowerInvariant();
            if (!classifier.IsPromptEligible(syntheticKey))
            {
                return CapsuleAdmissionResult.Reject("class", entry.Key, entry.Class);
            }
        }

        // 2. 引用完整（前缀词表唯一来源 = ContextCapsuleV1.RefPrefixes）
        foreach (var reference in EnumerateReferences(capsule))
        {
            if (!HasKnownPrefix(reference) || !resolver.CanResolve(reference))
            {
                return CapsuleAdmissionResult.Reject("ref", reference);
            }
        }

        // 3. 预算（总量 + 分类预算）
        var used = capsule.ComputeUsedChars();
        if (used > capsule.Budget.MaxChars)
        {
            return CapsuleAdmissionResult.Reject("budget", used.ToString(), capsule.Budget.MaxChars.ToString());
        }

        foreach (var group in capsule.Entries.GroupBy(e => e.Class, StringComparer.Ordinal))
        {
            if (classifier.Manifest.Budgets.TryGetValue(group.Key, out var cap))
            {
                var classUsed = group.Sum(e => (e.Value?.Length ?? 0) + (e.Ref?.Length ?? 0) + (e.Summary?.Length ?? 0));
                if (classUsed > cap)
                {
                    return CapsuleAdmissionResult.Reject("class-budget", group.Key, classUsed.ToString(), cap.ToString());
                }
            }
        }

        // 4. 血缘无环
        if (CapsuleLineage.HasCycle(parentOf, capsule.CapsuleId))
        {
            return CapsuleAdmissionResult.Reject("lineage", capsule.CapsuleId);
        }

        // 5. 丢弃可见
        foreach (var drop in capsule.Drops)
        {
            if (string.IsNullOrWhiteSpace(drop.Reason))
            {
                return CapsuleAdmissionResult.Reject("drops", drop.Ref);
            }
        }

        return CapsuleAdmissionResult.Pass();
    }

    private static IEnumerable<string> EnumerateReferences(ContextCapsuleV1 capsule)
    {
        foreach (var entry in capsule.Entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.Ref)) yield return entry.Ref;
        }

        foreach (var node in capsule.Refs.Nodes) yield return node;
        foreach (var frame in capsule.Refs.Frames) yield return frame;
        foreach (var round in capsule.Refs.Rounds) yield return round;
    }

    private static bool HasKnownPrefix(string reference)
        => ContextCapsuleV1.RefPrefixes.Any(prefix => reference.StartsWith(prefix, StringComparison.Ordinal)
            && reference.Length > prefix.Length);
}
