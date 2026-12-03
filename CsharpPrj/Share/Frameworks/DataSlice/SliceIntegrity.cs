using System.Text;

namespace Share.DataSlice;

/// <summary>
/// 完整性纯函数：门禁脚本与运行期回放共用同一实现（判据单源，禁门禁另写一套比较逻辑）。
/// </summary>
public static class SliceIntegrity
{
    /// <summary>seq 连续且无重复（顺序输入）。</summary>
    public static bool Continuity(IReadOnlyList<ChangeRecord> sorted)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].Seq != sorted[i - 1].Seq + 1) return false;
        }

        return true;
    }

    /// <summary>链连续：Next(n) == Prev(n+1)。</summary>
    public static bool ChainContinuity(IReadOnlyList<ChangeRecord> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        for (var i = 1; i < history.Count; i++)
        {
            if (history[i - 1].Next != history[i].Prev) return false;
        }

        return true;
    }

    /// <summary>摘要：对已排序的 <c>表|键|哈希</c> 行拼接后取 SHA-256（锚点/回放共用）。</summary>
    public static ContentId Digest(IEnumerable<string> sortedKeyHashLines)
    {
        ArgumentNullException.ThrowIfNull(sortedKeyHashLines);
        var builder = new StringBuilder();
        foreach (var line in sortedKeyHashLines)
        {
            builder.Append(line);
            builder.Append('\n');
        }

        return ContentId.FromText(builder.ToString());
    }

    /// <summary>非空 cause 占比（SL7 判据输入）。</summary>
    public static double CauseCoverage(IEnumerable<ChangeRecord> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var total = 0;
        var withCause = 0;
        foreach (var change in changes)
        {
            total++;
            if (!string.IsNullOrWhiteSpace(change.CauseJson)) withCause++;
        }

        return total == 0 ? 1.0 : (double)withCause / total;
    }

    /// <summary>与区间 [lo,hi] 相交的缺口数（用于门禁 S3）。</summary>
    public static int CountGapsIntersecting(IEnumerable<GapRecord> gaps, long lo, long hi)
    {
        ArgumentNullException.ThrowIfNull(gaps);
        var count = 0;
        foreach (var gap in gaps)
        {
            if (gap.SeqLo <= hi && gap.SeqHi >= lo) count++;
        }

        return count;
    }

    /// <summary>区间内缺口是否覆盖全部空洞（S1/S3 合成判据：不连续处必有 gap）。</summary>
    public static bool HolesCoveredByGaps(IReadOnlyList<ChangeRecord> sorted, IEnumerable<GapRecord> gaps)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        ArgumentNullException.ThrowIfNull(gaps);
        if (sorted.Count <= 1) return true;

        var gapList = gaps.ToList();
        for (var i = 1; i < sorted.Count; i++)
        {
            var lo = sorted[i - 1].Seq;
            var hi = sorted[i].Seq;
            if (hi == lo + 1) continue;
            if (CountGapsIntersecting(gapList, lo, hi) == 0) return false;
        }

        return true;
    }

    /// <summary>
    /// 终裁引用齐全：每个 <c>&lt;prefix&gt;:&lt;startSuffix&gt;</c> 必须有恰好一个对应的
    /// <c>&lt;prefix&gt;:&lt;terminalSuffix&gt;</c>（E7/E10 的结构载体：不读日志）。
    /// 返回缺失终裁的 start 引用名（空集 = 通过）。
    /// </summary>
    public static IReadOnlyList<string> MissingTerminalRefs(
        IEnumerable<SliceRef> refs,
        string startSuffix = ":start",
        string terminalSuffix = ":settle")
    {
        ArgumentNullException.ThrowIfNull(refs);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var starts = new List<(string Scope, string Name)>();
        foreach (var reference in refs)
        {
            names.Add(reference.Scope + "\u0000" + reference.Name);
            if (!reference.Name.EndsWith(startSuffix, StringComparison.Ordinal)) continue;
            starts.Add((reference.Scope, reference.Name[..^startSuffix.Length]));
        }

        var missing = new List<string>();
        foreach (var (scope, prefix) in starts)
        {
            var terminal = prefix + terminalSuffix;
            if (!names.Contains(scope + "\u0000" + terminal)) missing.Add(prefix + startSuffix);
        }

        return missing;
    }

    /// <summary>引用重复计数（同 (scope,name) 出现 &gt;1 次；载体通常以主键阻止，此处用于跨载体复核）。</summary>
    public static int DuplicateRefCount(IEnumerable<SliceRef> refs)
    {
        ArgumentNullException.ThrowIfNull(refs);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = 0;
        foreach (var reference in refs)
        {
            if (!seen.Add(reference.Scope + "\u0000" + reference.Name)) duplicates++;
        }

        return duplicates;
    }
}
