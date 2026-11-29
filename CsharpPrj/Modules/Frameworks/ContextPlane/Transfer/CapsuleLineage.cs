namespace Modules.Frameworks.ContextPlane;

/// <summary>血缘校验：<c>parentCapsuleId</c> 链无环（自指/回环即拒绝）。</summary>
public static class CapsuleLineage
{
    public static bool HasCycle(IReadOnlyDictionary<string, string?> parentOf, string capsuleId)
    {
        ArgumentNullException.ThrowIfNull(parentOf);
        if (string.IsNullOrWhiteSpace(capsuleId)) return false;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = capsuleId;
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (!seen.Add(current)) return true;
            current = parentOf.TryGetValue(current, out var parent) ? parent : null;
        }

        return false;
    }
}
