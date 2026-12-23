#nullable enable

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Frameworks.BaseMaintenance;

/// <summary>整行 Doc 精确去重维护域模板：按 Doc 内容分组、保留最小 Id、游标批与 Verify；存储读写由宿主端口实现。</summary>
public abstract class DuplicateDocMaintenanceDomain : IMaintenanceDomain
{
    public sealed record DuplicateDocRow(long Id, string Doc);

    private readonly MaintenanceDomainDescriptor _descriptor;
    private readonly string _table;

    protected DuplicateDocMaintenanceDomain(
        MaintenanceDomainDescriptor descriptor,
        string table)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _table = table ?? throw new ArgumentNullException(nameof(table));
    }

    public MaintenanceDomainDescriptor Descriptor => _descriptor;

    protected virtual bool SourceAvailable => true;

    protected abstract IReadOnlyList<DuplicateDocRow> ReadDocs();

    protected abstract int DeleteIds(IReadOnlyList<long> ids, CancellationToken cancellationToken);

    public MaintenanceAssessment Assess(MaintenanceAssessmentContext context, CancellationToken cancellationToken = default)
    {
        context.Validate();
        if (!SourceAvailable) return MaintenanceAssessment.Empty("agentDb missing");
        var groups = LoadDuplicateGroups();
        var duplicateRows = groups.Sum(static g => g.Count - 1);
        long bytes = 0;
        foreach (var group in groups) bytes += Math.Max(0, group.Count - 1) * Encoding.UTF8.GetByteCount(group.Doc);
        return new MaintenanceAssessment(
            groups.Count,
            bytes,
            string.Format(CultureInfo.InvariantCulture, "duplicateGroups={0};duplicateRows={1}", groups.Count, duplicateRows));
    }

    public MaintenanceBatchResult ExecuteBatch(MaintenanceBatchContext context, CancellationToken cancellationToken = default)
    {
        context.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        if (!SourceAvailable) return MaintenanceBatchResult.Done();
        var groups = LoadDuplicateGroups();
        var selected = groups
            .Where(g => context.Cursor is null || string.CompareOrdinal(g.DigestId, context.Cursor) > 0)
            .Take(context.BatchSize)
            .ToList();
        if (selected.Count == 0) return MaintenanceBatchResult.Done();
        var hasMore = groups.Any(g => string.CompareOrdinal(g.DigestId, selected[^1].DigestId) > 0);
        var nextCursor = hasMore ? selected[^1].DigestId : null;
        if (context.DryRun)
        {
            return new MaintenanceBatchResult(
                selected.Count,
                Changed: 0,
                BytesReclaimed: 0,
                hasMore,
                nextCursor,
                "would-dedup");
        }

        var deleted = 0;
        long bytes = 0;
        foreach (var group in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ids = group.Ids.Skip(1).ToList();
            var groupDeleted = DeleteIds(ids, cancellationToken);
            deleted += groupDeleted;
            bytes += groupDeleted * (long)Encoding.UTF8.GetByteCount(group.Doc);
        }

        return new MaintenanceBatchResult(
            selected.Count,
            Changed: deleted,
            BytesReclaimed: bytes,
            hasMore,
            nextCursor,
            deleted > 0 ? string.Format(CultureInfo.InvariantCulture, "deleted={0}", deleted) : null);
    }

    public MaintenanceVerificationResult Verify(MaintenanceVerificationContext context, CancellationToken cancellationToken = default)
    {
        context.Validate();
        if (!SourceAvailable) return MaintenanceVerificationResult.Ok();
        var groups = LoadDuplicateGroups();
        return groups.Count == 0
            ? MaintenanceVerificationResult.Ok()
            : MaintenanceVerificationResult.Fail(
                string.Format(CultureInfo.InvariantCulture, "{0}:duplicate-doc-groups={1}", _table, groups.Count));
    }

    private List<DuplicateGroup> LoadDuplicateGroups()
    {
        var result = new List<DuplicateGroup>();
        var rows = ReadDocs();
        var byDoc = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        var docs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var doc = row.Doc;
            if (!byDoc.TryGetValue(doc, out var ids))
            {
                ids = new List<long>();
                byDoc[doc] = ids;
                docs[doc] = doc;
            }
            ids.Add(row.Id);
        }
        foreach (var pair in byDoc)
        {
            if (pair.Value.Count <= 1) continue;
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pair.Key))).ToLowerInvariant();
            result.Add(new DuplicateGroup(digest, docs[pair.Key], pair.Value));
        }
        result.Sort(static (a, b) => string.CompareOrdinal(a.DigestId, b.DigestId));
        return result;
    }

    private sealed record DuplicateGroup(string DigestId, string Doc, List<long> Ids)
    {
        public int Count => Ids.Count;
    }
}
