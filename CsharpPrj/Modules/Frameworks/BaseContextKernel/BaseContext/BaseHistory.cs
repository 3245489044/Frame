namespace Modules.Frameworks.BaseContextKernel;

/// <summary>基础历史条目类型（可跨会话复用的沉淀事实，不是原始对话转储）。</summary>
public enum BaseHistoryKind
{
    Invariant = 0,
    Decision = 1,
    Fact = 2,
    OpenIssue = 3,
    Verification = 4,
    Outline = 5,
    FileState = 6,
    ArtifactState = 7,
    RecipeHint = 8,
}

/// <summary>基础历史条目生命周期状态。</summary>
public enum BaseHistoryStatus
{
    Draft = 0,
    Active = 1,
    Superseded = 2,
    Expired = 3,
    Rejected = 4,
}

/// <summary>基础历史条目：带作用域、来源链、内容摘要与可失效绑定。</summary>
public sealed record BaseHistoryEntry
{
    public required string EntryId { get; init; }
    public required BaseScopeRef Scope { get; init; }
    public string? TaskFamily { get; init; }
    public required BaseHistoryKind Kind { get; init; }
    public required string Title { get; init; }
    public required string Summary { get; init; }
    public required string ContentDigest { get; init; }
    public string? PayloadRef { get; init; }
    public string SourceKind { get; init; } = "run";
    public string? SourceTaskKey { get; init; }
    public string? SourceRunId { get; init; }
    public string? SourceRef { get; init; }

    /// <summary>来源文件/文档摘要；文件变更后用于判定条目 stale。</summary>
    public string? SourceDigest { get; init; }

    /// <summary>验证证据/验证类型（可为空，表示未经独立验证）。</summary>
    public string? Verification { get; init; }

    public double Confidence { get; init; } = 1.0;
    public BaseHistoryStatus Status { get; init; } = BaseHistoryStatus.Active;
    public string? SupersedesEntryId { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public BaseContextVisibility? Visibility { get; init; }
    public DateTimeOffset? UpdatedAtUtc { get; init; }
    public int UseCount { get; init; }

    public BaseContextVisibility EffectiveVisibility
        => Visibility ?? BaseScopeKeys.DefaultVisibility(Scope.Kind);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(EntryId)) throw new ArgumentException("base-history-entry-id-empty");
        if (Scope is null) throw new ArgumentException("base-history-scope-null");
        if (string.IsNullOrWhiteSpace(Title)) throw new ArgumentException("base-history-title-empty:" + EntryId);
        if (string.IsNullOrWhiteSpace(Summary)) throw new ArgumentException("base-history-summary-empty:" + EntryId);
        if (string.IsNullOrWhiteSpace(ContentDigest)) throw new ArgumentException("base-history-content-digest-empty:" + EntryId);
        if (Confidence is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(Confidence), "confidence must be in [0,1]");
        if (UseCount < 0) throw new ArgumentOutOfRangeException(nameof(UseCount));
    }
}

/// <summary>基础历史条目排序优先级（数字越小越优先进入上下文包）。</summary>
public static class BaseHistoryPriority
{
    public static int Of(BaseHistoryKind kind) => kind switch
    {
        BaseHistoryKind.Invariant => 0,
        BaseHistoryKind.Decision => 1,
        BaseHistoryKind.Fact => 2,
        BaseHistoryKind.OpenIssue => 3,
        BaseHistoryKind.Verification => 4,
        BaseHistoryKind.Outline => 5,
        BaseHistoryKind.FileState => 6,
        BaseHistoryKind.ArtifactState => 7,
        BaseHistoryKind.RecipeHint => 8,
        _ => 99,
    };
}

/// <summary>基础历史有效性/作用域/去重合并规则（纯函数，唯一规则点）。</summary>
public static class BaseHistoryPolicy
{
    /// <summary>条目是否允许进入查询（作用域 + 任务族 + 可见性 + 生效状态）。</summary>
    public static bool IsEligible(BaseHistoryEntry entry, BaseScopeQuery query)
    {
        entry.Validate();
        if (entry.Status != BaseHistoryStatus.Active) return false;
        if (!query.Scope.ContainsScope(entry.Scope)) return false;
        if (!query.Scope.MatchesTaskFamily(entry.TaskFamily)) return false;
        return BaseScopeVisibility.IsVisible(entry.EffectiveVisibility, entry.Scope, entry.SourceTaskKey, query);
    }

    /// <summary>
    /// 来源有效性判定：若条目绑定 SourceDigest 且调用方给出当前摘要，二者不一致则视为 stale；
    /// 若调用方提供当前 superseded id 集合，命中者无效。
    /// </summary>
    public static bool IsSourceCurrent(BaseHistoryEntry entry, string? currentSourceDigest = null, IReadOnlySet<string>? supersededIds = null)
    {
        if (supersededIds is not null && supersededIds.Contains(entry.EntryId)) return false;
        if (!string.IsNullOrWhiteSpace(entry.SourceDigest)
            && !string.IsNullOrWhiteSpace(currentSourceDigest)
            && !string.Equals(entry.SourceDigest, currentSourceDigest, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 收敛为可注入集合：作用域/可见性过滤、状态过滤、按 supersedes 链下线旧条目、按内容摘要去重。
    /// <para>输出按优先级升序 + EntryId 稳定排序，保证同输入同输出。</para>
    /// </summary>
    public static IReadOnlyList<BaseHistoryEntry> ResolveActive(
        IEnumerable<BaseHistoryEntry> entries,
        BaseScopeQuery query,
        Func<BaseHistoryEntry, bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(query);
        var candidates = entries.Where(e => IsEligible(e, query) && (isCurrent?.Invoke(e) ?? true)).ToList();

        // supersedes：被同名条目标记为替代的旧条目，若替代者仍有效则下线旧条目。
        var superseded = new HashSet<string>(
            candidates.Where(e => !string.IsNullOrWhiteSpace(e.SupersedesEntryId)).Select(e => e.SupersedesEntryId!),
            StringComparer.Ordinal);
        candidates = candidates.Where(e => !superseded.Contains(e.EntryId)).ToList();

        // 同一 (Scope, Kind, ContentDigest) 去重：保留更新时间较新或 EntryId 较大者（确定性）。
        var deduped = new Dictionary<string, BaseHistoryEntry>(StringComparer.Ordinal);
        foreach (var entry in candidates)
        {
            var key = entry.Scope.CanonicalKey + "\u001f" + (int)entry.Kind + "\u001f" + entry.ContentDigest;
            if (!deduped.TryGetValue(key, out var existing) || IsNewer(entry, existing))
            {
                deduped[key] = entry;
            }
        }

        return deduped.Values
            .OrderBy(e => BaseHistoryPriority.Of(e.Kind))
            .ThenBy(e => e.Scope.Kind)
            .ThenBy(e => e.EntryId, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsNewer(BaseHistoryEntry candidate, BaseHistoryEntry existing)
    {
        var c = candidate.UpdatedAtUtc ?? DateTimeOffset.MinValue;
        var e = existing.UpdatedAtUtc ?? DateTimeOffset.MinValue;
        if (c != e) return c > e;
        return string.CompareOrdinal(candidate.EntryId, existing.EntryId) > 0;
    }
}

/// <summary>基础历史合并计划：记录新增/替换/拒绝，用于 RunFinisher 写库与审计。</summary>
public sealed record BaseHistoryMergeResult(
    IReadOnlyList<BaseHistoryEntry> Accepted,
    IReadOnlyList<BaseHistoryEntry> Rejected,
    IReadOnlyList<string> SupersededEntryIds,
    IReadOnlyList<string> Warnings);

public static class BaseHistoryMerge
{
    /// <summary>
    /// 合并新提取条目到已有集合：校验作用域必须在输入作用域链内、补全来源字段、拒绝重复内容与新条目自相矛盾。
    /// </summary>
    public static BaseHistoryMergeResult Merge(
        IEnumerable<BaseHistoryEntry> existing,
        IEnumerable<BaseHistoryEntry> incoming,
        BaseScopeKey inputScope,
        string? sourceTaskKey,
        string? sourceRunId)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(inputScope);
        var warnings = new List<string>();
        var rejected = new List<BaseHistoryEntry>();
        var supersededIds = new HashSet<string>(StringComparer.Ordinal);
        var existingByName = existing.ToDictionary(e => e.EntryId, StringComparer.Ordinal);
        var accepted = FilterAndStamp(incoming, inputScope, sourceTaskKey, sourceRunId,
            existingByName, warnings, rejected, supersededIds);

        // 同摘要同作用域的新条目合并：后到的 supersedes 先到的（由调用方决定顺序）。
        var seen = new Dictionary<string, BaseHistoryEntry>(StringComparer.Ordinal);
        var finalAccepted = new List<BaseHistoryEntry>();
        foreach (var entry in accepted)
        {
            var key = entry.Scope.CanonicalKey + "\u001f" + (int)entry.Kind + "\u001f" + entry.ContentDigest;
            if (seen.TryGetValue(key, out var prior))
            {
                if (!string.Equals(prior.EntryId, entry.EntryId, StringComparison.Ordinal))
                {
                    supersededIds.Add(prior.EntryId);
                }
            }

            seen[key] = entry;
            finalAccepted.Add(entry);
        }

        return new BaseHistoryMergeResult(finalAccepted, rejected, supersededIds.ToArray(), warnings);
    }

    /// <summary>仅做作用域/字段校验与来源补全（不含合并去重）；供蒸馏管线单点校验，写库时再由 Merge 统一合并。</summary>
    public static BaseHistoryMergeResult ValidateEntries(
        IEnumerable<BaseHistoryEntry> incoming,
        BaseScopeKey inputScope,
        string? sourceTaskKey,
        string? sourceRunId)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(inputScope);
        var warnings = new List<string>();
        var rejected = new List<BaseHistoryEntry>();
        var supersededIds = new HashSet<string>(StringComparer.Ordinal);
        var accepted = FilterAndStamp(incoming, inputScope, sourceTaskKey, sourceRunId,
            new Dictionary<string, BaseHistoryEntry>(StringComparer.Ordinal), warnings, rejected, supersededIds);
        return new BaseHistoryMergeResult(accepted, rejected, supersededIds.ToArray(), warnings);
    }

    private static List<BaseHistoryEntry> FilterAndStamp(
        IEnumerable<BaseHistoryEntry> incoming,
        BaseScopeKey inputScope,
        string? sourceTaskKey,
        string? sourceRunId,
        IReadOnlyDictionary<string, BaseHistoryEntry> existingByName,
        List<string> warnings,
        List<BaseHistoryEntry> rejected,
        HashSet<string> supersededIds)
    {
        var accepted = new List<BaseHistoryEntry>();
        var chain = inputScope.InheritanceChain().Select(s => s.CanonicalKey).ToHashSet(StringComparer.Ordinal);

        foreach (var raw in incoming)
        {
            try
            {
                raw.Validate();
            }
            catch (Exception ex)
            {
                rejected.Add(raw);
                warnings.Add("invalid-entry:" + raw.EntryId + ":" + ex.Message);
                continue;
            }

            if (!chain.Contains(raw.Scope.CanonicalKey))
            {
                rejected.Add(raw);
                warnings.Add("scope-out-of-request:" + raw.EntryId + ":" + raw.Scope.CanonicalKey);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(raw.TaskFamily) && raw.TaskFamily != "*"
                && !string.Equals(raw.TaskFamily, inputScope.TaskFamily, StringComparison.Ordinal))
            {
                rejected.Add(raw);
                warnings.Add("task-family-out-of-request:" + raw.EntryId + ":" + raw.TaskFamily);
                continue;
            }

            var entry = raw with
            {
                SourceTaskKey = raw.SourceTaskKey ?? sourceTaskKey,
                SourceRunId = raw.SourceRunId ?? sourceRunId,
                UpdatedAtUtc = raw.UpdatedAtUtc ?? DateTimeOffset.UtcNow,
                Visibility = raw.Visibility ?? BaseScopeKeys.DefaultVisibility(raw.Scope.Kind),
            };

            if (!string.IsNullOrWhiteSpace(entry.SupersedesEntryId))
            {
                if (!existingByName.ContainsKey(entry.SupersedesEntryId!))
                {
                    warnings.Add("supersedes-missing:" + entry.EntryId + "->" + entry.SupersedesEntryId);
                }
                else
                {
                    supersededIds.Add(entry.SupersedesEntryId!);
                }
            }

            accepted.Add(entry);
        }

        return accepted;
    }
}
