using System.Linq;
using System.Text;

namespace Share.DataSlice;

/// <summary>
/// 完整性纯函数：门禁脚本与运行期回放共用同一实现（判据单源，禁门禁另写一套比较逻辑）。
/// </summary>
public static class SliceIntegrity
{
    /// <summary>维护压缩产生的预期缺口原因：覆盖空洞但不计为材料缺口。</summary>
    public const string PrunedGapReason = "pruned";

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

    /// <summary>判据前置：material gap 的计算要求严格升序且无重复（LowerBound 假设）。</summary>
    private static void EnsureSortedUnique(IReadOnlyList<ChangeRecord> sorted)
    {
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].Seq <= sorted[i - 1].Seq)
            {
                throw new ArgumentException(
                    $"material gap 判据要求 seq 严格升序且无重复（index {i}: {sorted[i - 1].Seq} -> {sorted[i].Seq}）。",
                    nameof(sorted));
            }
        }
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

        var gapList = ValidGaps(sorted, gaps);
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
    /// 缺口是否**结构有效**：其声明的 seq 区间内确实存在未被任何变更覆盖的位置。
    /// <para>
    /// 为什么需要：旧实现按「写失败次数」登记 <c>seq+1..seq+1</c> 的 gap，而后续成功的变更正好占用该 seq ⇒
    /// 同一位置既「缺」又「有」。这类陈旧/伪 gap 若参与判定，会把健康账本永久判为不可判定
    /// （历史实现按失败次数登记，实测一次启动 265 条；读面因此长期报不可判定）。判据只承认有真实空洞支撑的 gap。
    /// </para>
    /// </summary>
    /// <param name="gap">待判 gap。</param>
    /// <param name="sorted">按 <see cref="ChangeRecord.Seq"/> 升序的变更全集（禁传过滤后的子集）。</param>
    public static bool IsGapMaterial(GapRecord gap, IReadOnlyList<ChangeRecord> sorted)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        EnsureSortedUnique(sorted);
        if (gap.SeqHi < gap.SeqLo) return false;

        var covered = 0L;
        var index = LowerBound(sorted, gap.SeqLo);
        for (; index < sorted.Count && sorted[index].Seq <= gap.SeqHi; index++) covered++;
        return covered < gap.SeqHi - gap.SeqLo + 1;
    }

    /// <summary>结构有效的缺口集合（陈旧/伪 gap 被排除；输入须按 seq 严格升序）。</summary>
    public static IReadOnlyList<GapRecord> MaterialGaps(IReadOnlyList<ChangeRecord> sorted, IEnumerable<GapRecord> gaps)
    {
        ArgumentNullException.ThrowIfNull(sorted);
        ArgumentNullException.ThrowIfNull(gaps);
        return ValidGaps(sorted, gaps)
            .Where(static g => !IsPrunedGap(g))
            .ToArray();
    }

    private static IReadOnlyList<GapRecord> ValidGaps(IReadOnlyList<ChangeRecord> sorted, IEnumerable<GapRecord> gaps)
    {
        EnsureSortedUnique(sorted);
        var result = new List<GapRecord>();
        foreach (var gap in gaps)
        {
            if (IsGapMaterial(gap, sorted)) result.Add(gap);
        }

        return result;
    }

    public static bool IsPrunedGap(GapRecord gap)
        => string.Equals(gap.Reason, PrunedGapReason, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 读面统一裁决（gap/hole/重复的单一入口）：三处读面（history/timeline/continuity）共用，禁各自物化。
    /// <paramref name="allChanges"/> 必须是「判据区间内的全部变更」（禁传按键过滤后的子集，否则真实缺口会被判成陈旧）。
    /// </summary>
    public static SliceGapVerdict GapVerdict(
        IReadOnlyList<ChangeRecord> allChanges, IEnumerable<GapRecord> gaps, long lo, long hi)
    {
        ArgumentNullException.ThrowIfNull(allChanges);
        ArgumentNullException.ThrowIfNull(gaps);
        EnsureNonDecreasing(allChanges);

        // 重复 seq = 账本损坏（红），不是不可判定：去重投影后仍给出 material gap/hole，重复数单独计数。
        var distinct = new List<ChangeRecord>(allChanges.Count);
        var previous = long.MinValue;
        foreach (var record in allChanges)
        {
            if (record.Seq == previous) continue;
            previous = record.Seq;
            distinct.Add(record);
        }

        // 判据区间外的 legacy gap 与本次读数无关：若不过滤，窗口内没有对应变更 ⇒ 每条区间外 gap 都会被判 material
        // （2026-12-12 实测：history 只含 2 条变更却报 gap=268 = 区间外 gap 数）。
        var inRange = new List<GapRecord>();
        foreach (var gap in gaps)
        {
            if (gap.SeqHi >= lo && gap.SeqLo <= hi) inRange.Add(gap);
        }

        var valid = ValidGaps(distinct, inRange);
        var material = valid.Where(static g => !IsPrunedGap(g)).ToArray();
        var duplicates = allChanges.Count - distinct.Count;
        var holes = 0;
        for (var i = 1; i < distinct.Count; i++)
        {
            if (distinct[i].Seq == distinct[i - 1].Seq + 1) continue;
            if (CountGapsIntersecting(valid, distinct[i - 1].Seq, distinct[i].Seq) == 0) holes++;
        }

        return new SliceGapVerdict(material.Length, holes, duplicates);
    }

    /// <summary>
    /// 覆盖裁决（唯一三态入口）：开放覆盖缺口 ⇒ <see cref="CoverageVerdict.Incomplete"/>；登记面不可得 ⇒
    /// <see cref="CoverageVerdict.Unknown"/>；给定必需表白名单时，名单外的缺口不计入（capture=off 的表不进判据）。
    /// <para>与 <see cref="GapVerdict"/> 正交：本判据只看「未入账事项」，不看 seq 洞。</para>
    /// </summary>
    public static CoverageVerdict CoverageVerdictOf(
        IEnumerable<CoverageGapRecord>? gaps, IReadOnlyCollection<string>? requiredTables = null)
    {
        if (gaps is null) return CoverageVerdict.Unknown;

        var open = 0;
        foreach (var gap in gaps)
        {
            if (gap.Status != CoverageGapStatus.Open) continue;
            if (requiredTables is { Count: > 0 } && !requiredTables.Contains(gap.Table)) continue;
            open++;
        }

        return open == 0 ? CoverageVerdict.Complete : CoverageVerdict.Incomplete;
    }

    /// <summary>判据前置：输入必须按 seq 非降序（乱序会让「缺口」判定失真 ⇒ 直接拒绝，禁静默降级）。</summary>
    private static void EnsureNonDecreasing(IReadOnlyList<ChangeRecord> sorted)
    {
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].Seq < sorted[i - 1].Seq)
            {
                throw new ArgumentException(
                    $"变更集合必须按 seq 升序（index {i}: {sorted[i - 1].Seq} -> {sorted[i].Seq}）；禁传乱序子集。",
                    nameof(sorted));
            }
        }
    }

    private static int LowerBound(IReadOnlyList<ChangeRecord> sorted, long seq)
    {
        var lo = 0;
        var hi = sorted.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (sorted[mid].Seq < seq) lo = mid + 1;
            else hi = mid;
        }

        return lo;
    }

    /// <summary>
    /// 终裁引用齐全（单后缀口径；仅用于「调用方已确定单一 scope」的场合）。
    /// </summary>
    public static IReadOnlyList<string> MissingTerminalRefs(
        IEnumerable<SliceRef> refs,
        string startSuffix = ":start",
        string terminalSuffix = ":settle")
        => MissingTerminalRefs(refs, _ => (startSuffix, terminalSuffix));

    /// <summary>
    /// 终裁引用齐全（按 scope 取后缀对）：每个 <c>&lt;prefix&gt;:&lt;start&gt;</c> 必须有恰好一个对应的
    /// <c>&lt;prefix&gt;:&lt;terminal(scope)&gt;</c>（E7/E10 的结构载体：不读日志）。
    /// <para>禁单一默认参数：不同 scope 的终裁后缀不同，混用会让某一 scope 恒报 missing&gt;0。</para>
    /// 返回缺失终裁的 start 引用名（空集 = 通过）。
    /// </summary>
    public static IReadOnlyList<string> MissingTerminalRefs(
        IEnumerable<SliceRef> refs,
        Func<string, (string Start, string Terminal)> suffixPairOfScope)
    {
        ArgumentNullException.ThrowIfNull(refs);
        ArgumentNullException.ThrowIfNull(suffixPairOfScope);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var starts = new List<(string Scope, string Name)>();
        foreach (var reference in refs)
        {
            names.Add(reference.Scope + "\u0000" + reference.Name);
            var pair = suffixPairOfScope(reference.Scope);
            if (pair.Start is null || !reference.Name.EndsWith(pair.Start, StringComparison.Ordinal)) continue;
            starts.Add((reference.Scope, reference.Name[..^pair.Start.Length]));
        }

        var missing = new List<string>();
        foreach (var (scope, prefix) in starts)
        {
            var terminal = prefix + suffixPairOfScope(scope).Terminal;
            if (!names.Contains(scope + "\u0000" + terminal)) missing.Add(prefix + suffixPairOfScope(scope).Start);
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

    /// <summary>append-only 违规数：非 <see cref="ChangeOp.Insert"/> 的 op 计数（事件表纪律判据）。</summary>
    public static int AppendOnlyViolations(IEnumerable<ChangeRecord> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var violations = 0;
        foreach (var change in changes)
        {
            if (change.Op != ChangeOp.Insert) violations++;
        }

        return violations;
    }

    /// <summary>同键写者计数：每个 (表,键) 的 <c>segment_id</c> 去重数（运行期单写者判据）。</summary>
    public static IReadOnlyDictionary<(string Table, string Key), int> WriterCounts(IEnumerable<ChangeRecord> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var result = new Dictionary<(string Table, string Key), int>();
        var writers = new Dictionary<(string Table, string Key), HashSet<string>>();
        foreach (var change in changes)
        {
            var key = (change.Table, change.Key);
            if (!writers.TryGetValue(key, out var set))
            {
                writers[key] = set = new HashSet<string>(StringComparer.Ordinal);
            }

            var segment = change.Coordinates?.SegmentId;
            if (string.IsNullOrWhiteSpace(segment)) continue;
            set.Add(segment);
            result[key] = set.Count;
        }

        return result;
    }
}
