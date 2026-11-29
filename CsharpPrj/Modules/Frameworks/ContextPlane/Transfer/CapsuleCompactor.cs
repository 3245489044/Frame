namespace Modules.Frameworks.ContextPlane;

/// <summary>压缩结果（Ok=false ⇒ 压缩后仍超限，调用方必须拒绝交接）。</summary>
public sealed record CapsuleCompaction(bool Ok, ContextCapsuleV1 Capsule, string? Reason);

/// <summary>
/// 超限压缩：先把 Working 的 value 降级为 ref-only（摘要保留），仍超限则拒绝。
/// <para>原始值不丢：降级项进 <c>drops[]</c>（reason = compacted:summary-only），原文留在其 artifact。</para>
/// </summary>
public static class CapsuleCompactor
{
    public static CapsuleCompaction Compact(ContextCapsuleV1 capsule)
    {
        ArgumentNullException.ThrowIfNull(capsule);

        if (capsule.ComputeUsedChars() <= capsule.Budget.MaxChars)
        {
            return new CapsuleCompaction(true, capsule, null);
        }

        var drops = capsule.Drops.ToList();
        var entries = new List<CapsuleEntry>(capsule.Entries.Count);
        var changed = false;
        foreach (var entry in capsule.Entries)
        {
            if (string.Equals(entry.Class, DataClasses.Working, StringComparison.Ordinal) && !string.IsNullOrEmpty(entry.Value))
            {
                changed = true;
                drops.Add(new CapsuleDrop(entry.Ref ?? "node:" + entry.Key, entry.Class, "compacted:summary-only"));
                entries.Add(entry with { Value = null });
                continue;
            }

            entries.Add(entry);
        }

        if (!changed)
        {
            return new CapsuleCompaction(false, capsule, "capsule-budget-exceeded");
        }

        var compacted = CapsuleAssembler.Build(
            capsule.CapsuleId,
            capsule.ParentCapsuleId,
            capsule.TaskKey,
            capsule.Round,
            capsule.FromStage,
            capsule.ToStage,
            entries,
            capsule.Refs,
            drops,
            capsule.SourceMissing,
            capsule.Budget.MaxChars);

        return compacted.ComputeUsedChars() > capsule.Budget.MaxChars
            ? new CapsuleCompaction(false, compacted, "capsule-budget-exceeded")
            : new CapsuleCompaction(true, compacted, null);
    }
}
