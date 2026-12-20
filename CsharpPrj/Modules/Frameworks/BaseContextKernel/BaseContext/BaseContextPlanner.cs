using System.Text;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>上下文包规划请求：查询作用域、预算与可选类型过滤。</summary>
public sealed record BaseContextQuery
{
    public required BaseScopeQuery ScopeQuery { get; init; }
    public int MaxChars { get; init; } = 16000;
    public int MaxEntries { get; init; } = 64;
    public IReadOnlySet<BaseHistoryKind>? AllowedKinds { get; init; }

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(ScopeQuery);
        if (MaxChars <= 0) throw new ArgumentOutOfRangeException(nameof(MaxChars));
        if (MaxEntries <= 0) throw new ArgumentOutOfRangeException(nameof(MaxEntries));
    }
}

/// <summary>上下文包条目（折叠后的短摘要 + digest/来源，不内联大正文）。</summary>
public sealed record BaseContextPackEntry(
    string EntryId,
    BaseScopeRef Scope,
    BaseHistoryKind Kind,
    string Title,
    string Summary,
    string ContentDigest,
    int Priority,
    int Chars,
    string? SourceTaskKey,
    string? SourceDigest,
    string? Verification);

/// <summary>被排除条目（reason 非空；禁静默丢弃）。</summary>
public sealed record BaseContextPackDrop(string EntryId, string Reason);

/// <summary>确定性上下文包：同输入必同 digest；包含已选条目、全部 drops 与体积账。</summary>
public sealed record BaseContextPack(
    BaseScopeKey ScopeKey,
    IReadOnlyList<BaseContextPackEntry> Entries,
    IReadOnlyList<BaseContextPackDrop> Drops,
    int UsedChars,
    int MaxChars,
    string Digest);

/// <summary>
/// 基础上下文规划器：按作用域继承 + 有效性 + 优先级 + 预算生成确定性的可复用基础上下文包。
/// <para>纯函数、零 IO；调用方负责从存储读出候选条目与当前文件摘要校验函数。</para>
/// </summary>
public static class BaseContextPlanner
{
    public static BaseContextPack Plan(
        BaseContextQuery query,
        IEnumerable<BaseHistoryEntry> candidates,
        Func<BaseHistoryEntry, bool>? isCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Validate();
        ArgumentNullException.ThrowIfNull(candidates);

        var scopeKey = query.ScopeQuery.Scope;
        var all = candidates.Where(e => e is not null).ToArray();
        var eligible = new List<BaseHistoryEntry>();
        var drops = new List<BaseContextPackDrop>();

        foreach (var entry in all)
        {
            if (entry.Status != BaseHistoryStatus.Active)
            {
                drops.Add(new BaseContextPackDrop(entry.EntryId, "status:" + entry.Status.ToString().ToLowerInvariant()));
                continue;
            }

            if (!scopeKey.ContainsScope(entry.Scope))
            {
                drops.Add(new BaseContextPackDrop(entry.EntryId, "scope"));
                continue;
            }

            if (!scopeKey.MatchesTaskFamily(entry.TaskFamily))
            {
                drops.Add(new BaseContextPackDrop(entry.EntryId, "task-family"));
                continue;
            }

            if (!BaseScopeVisibility.IsVisible(entry.EffectiveVisibility, entry.Scope, entry.SourceTaskKey, query.ScopeQuery))
            {
                drops.Add(new BaseContextPackDrop(entry.EntryId, "visibility"));
                continue;
            }

            if (query.AllowedKinds is not null && !query.AllowedKinds.Contains(entry.Kind))
            {
                drops.Add(new BaseContextPackDrop(entry.EntryId, "kind-filtered"));
                continue;
            }

            if (isCurrent is not null && !isCurrent(entry))
            {
                drops.Add(new BaseContextPackDrop(entry.EntryId, "stale-or-superseded"));
                continue;
            }

            eligible.Add(entry);
        }

        // 复用统一收敛规则（supersedes/去重/排序），已丢弃的条目不再重复记录。
        var resolved = BaseHistoryPolicy.ResolveActive(eligible, query.ScopeQuery, isCurrent);
        var droppedIds = drops.Select(d => d.EntryId).ToHashSet(StringComparer.Ordinal);

        // ResolveActive 内部可能对 supersedes/重复项做下线，这里补齐可见的 drop 说明。
        var eligibleIds = eligible.Select(e => e.EntryId).ToHashSet(StringComparer.Ordinal);
        var resolvedIds = resolved.Select(e => e.EntryId).ToHashSet(StringComparer.Ordinal);
        foreach (var id in eligibleIds.Where(id => !resolvedIds.Contains(id) && !droppedIds.Contains(id)))
        {
            drops.Add(new BaseContextPackDrop(id, "superseded-or-duplicate"));
        }

        var selected = new List<BaseContextPackEntry>();
        var usedChars = 0;
        foreach (var entry in resolved)
        {
            if (selected.Count >= query.MaxEntries)
            {
                drops.Add(new BaseContextPackDrop(entry.EntryId, "max-entries"));
                continue;
            }

            var chars = ComputeChars(entry);
            if (usedChars + chars > query.MaxChars)
            {
                drops.Add(new BaseContextPackDrop(entry.EntryId, "budget"));
                continue;
            }

            selected.Add(new BaseContextPackEntry(
                entry.EntryId,
                entry.Scope,
                entry.Kind,
                entry.Title,
                entry.Summary,
                entry.ContentDigest,
                BaseHistoryPriority.Of(entry.Kind),
                chars,
                entry.SourceTaskKey,
                entry.SourceDigest,
                entry.Verification));
            usedChars += chars;
        }

        var digest = ComputePackDigest(scopeKey, selected);
        var orderedDrops = drops.OrderBy(d => d.EntryId, StringComparer.Ordinal).ThenBy(d => d.Reason, StringComparer.Ordinal).ToArray();
        return new BaseContextPack(scopeKey, selected, orderedDrops, usedChars, query.MaxChars, digest);
    }

    public static int ComputeChars(BaseHistoryEntry entry)
        => entry.Title.Length + entry.Summary.Length + entry.EntryId.Length + 3;

    /// <summary>将上下文包渲染为稳定文本块（供提示词注入；调用方仍可按自身格式包装）。</summary>
    public static string Render(BaseContextPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var sb = new StringBuilder();
        sb.AppendLine(RenderHeader(pack));

        foreach (var entry in pack.Entries)
        {
            sb.AppendLine(RenderEntry(entry));
        }

        if (pack.Drops.Count > 0)
        {
            sb.AppendLine("[BaseContextDrops]");
            foreach (var drop in pack.Drops)
            {
                sb.Append("- ").Append(drop.EntryId).Append(": ").Append(drop.Reason).AppendLine();
            }
        }

        return sb.ToString();
    }

    public static string RenderHeader(BaseContextPack pack)
        => RenderHeader(pack.ScopeKey, pack.Entries.Count, pack.UsedChars, pack.Digest);

    public static string RenderHeader(BaseScopeKey scopeKey, int entries, int usedChars, string digest)
    {
        ArgumentNullException.ThrowIfNull(scopeKey);
        var sb = new StringBuilder();
        sb.Append("[BaseContextPack] scope=").Append(scopeKey.TaskFamily)
            .Append(" project=").Append(scopeKey.ProjectKey);
        if (scopeKey.ModuleKey is not null) sb.Append(" module=").Append(scopeKey.ModuleKey);
        if (scopeKey.ObjectKey is not null) sb.Append(" object=").Append(scopeKey.ObjectKey);
        sb.Append(" entries=").Append(entries)
            .Append(" chars=").Append(usedChars)
            .Append(" digest=").Append(digest);
        return sb.ToString();
    }

    public static string RenderEntry(BaseContextPackEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var sb = new StringBuilder();
        sb.Append("- [").Append(entry.Kind.ToString().ToLowerInvariant()).Append("] ")
            .Append(entry.Title).Append(": ").Append(entry.Summary)
            .Append(" (id=").Append(entry.EntryId)
            .Append(", digest=").Append(entry.ContentDigest);
        if (!string.IsNullOrWhiteSpace(entry.SourceDigest)) sb.Append(", sourceDigest=").Append(entry.SourceDigest);
        sb.Append(')');
        return sb.ToString();
    }

    private static string ComputePackDigest(BaseScopeKey scopeKey, IReadOnlyList<BaseContextPackEntry> entries)
    {
        var sb = new StringBuilder();
        sb.Append(scopeKey.ProjectKey).Append('\u001f').Append(scopeKey.ModuleKey).Append('\u001f')
            .Append(scopeKey.ObjectKey).Append('\u001f').Append(scopeKey.TaskFamily);
        foreach (var entry in entries)
        {
            sb.Append('\u001e').Append(entry.EntryId).Append('\u001f').Append((int)entry.Kind)
                .Append('\u001f').Append(entry.ContentDigest).Append('\u001f').Append(entry.Priority);
        }

        return ContentDigest.ComputeUtf8(sb.ToString()).ToString();
    }
}
