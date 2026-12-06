using System;
using System.Collections.Generic;

namespace DataCenter.Protocol.Views;

public enum ViewReadStatus
{
    Ok,
    Empty,
    NotAttached,
    DataSetNotFound,
    Unavailable,
    Partial,
    LimitExceeded,
    InvalidQuery,
    UnsupportedQuery,
    Stale
}

/// <summary>分组统计针对完整过滤结果；Rows 只包含当前页命中该组的行，可为空。</summary>
public sealed record ViewGroup(
    string Key,
    IReadOnlyList<ViewRow> Rows,
    int TotalCount);

public sealed record ViewPage(
    ViewReadStatus Status,
    IReadOnlyList<ViewRow> Rows,
    IReadOnlyList<ViewGroup> Groups,
    IReadOnlyDictionary<string, object?> Aggregates,
    int? TotalCount,
    int Page,
    int PageCount,
    string? NextCursor,
    string? PrevCursor,
    string? Revision,
    string? Diagnostic,
    bool Complete = true)
{
    public static ViewPage Failure(
        ViewReadStatus status,
        int page = 0,
        string? diagnostic = null,
        bool complete = false)
        => new(status, Array.Empty<ViewRow>(), Array.Empty<ViewGroup>(),
            new Dictionary<string, object?>(), null, page, 0,
            null, null, null, diagnostic, complete);
}
