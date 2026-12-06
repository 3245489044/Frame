using System.Collections.Generic;

namespace DataCenter.Protocol.Records;

public enum RecordQueryMode
{
    Page,
    Cursor
}

public sealed record RecordQuery(
    string Domain,
    string? Filter = null,
    IReadOnlyDictionary<string, string>? FieldFilters = null,
    string? SortKey = null,
    bool Descending = false,
    int Page = 0,
    int PageSize = 100,
    string? Cursor = null,
    string? ParentKey = null,
    bool IncludeGroups = false,
    RecordQueryMode Mode = RecordQueryMode.Page);

public enum RecordReadStatus
{
    Ok,
    Empty,
    NotAttached,
    DomainNotFound,
    Unavailable,
    Partial,
    LimitExceeded,
    InvalidQuery,
    Stale
}

public sealed record RecordSummary(
    RecordId Id,
    string DisplayKey,
    IReadOnlyDictionary<string, string?> Values,
    string? Group = null,
    string? Revision = null);

public sealed record RecordGroup(
    string Name,
    IReadOnlyList<RecordSummary> Rows,
    int Total);

public sealed record RecordPage(
    RecordReadStatus Status,
    IReadOnlyList<RecordGroup> Groups,
    int? TotalCount,
    int Page,
    int PageCount,
    string? NextCursor,
    string? PrevCursor,
    string? Revision,
    string? Diagnostic)
{
    public static RecordPage Failure(
        RecordReadStatus status,
        int page = 0,
        string? diagnostic = null)
        => new(status, System.Array.Empty<RecordGroup>(), null, page, 0,
            null, null, null, diagnostic);
}
