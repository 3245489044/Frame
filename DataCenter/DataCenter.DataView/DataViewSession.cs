using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DataCenter.Protocol.Views;

namespace DataCenter.DataView;

public enum ViewPageMove
{
    First,
    Previous,
    Next,
    Last
}

/// <summary>
/// 区域/组件作用域的视图会话。所有查询变更都经 RefreshAsync 产生同一版快照；
/// 选择变更不触发查询。会话不包含编辑草稿，也不渲染 HTML。
/// </summary>
public sealed class DataViewSession
{
    private readonly IViewSource _source;
    private readonly ViewSelectionState _selection;
    private long _refreshVersion;

    public DataViewState State { get; }
    public ViewSelection Selection => _selection.Snapshot();
    public ViewSourceCapabilities Capabilities => _source.Capabilities;
    public ViewSnapshot? Current { get; private set; }

    public DataViewSession(
        IViewSource source,
        ViewQuery query,
        ViewSelectionMode selectionMode = ViewSelectionMode.Multiple,
        bool preserveAcrossPages = true)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        if (query is null) throw new ArgumentNullException(nameof(query));
        if (query.Page < 0 || query.PageSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(query), "Page >= 0 and PageSize > 0 are required.");
        State = new DataViewState(query, selectionMode);
        _selection = new ViewSelectionState(selectionMode, preserveAcrossPages);
    }

    public DataViewSession(
        IViewSource source,
        string dataSet,
        int pageSize = 100,
        ViewSelectionMode selectionMode = ViewSelectionMode.Multiple,
        bool preserveAcrossPages = true)
        : this(source, new ViewQuery(dataSet, PageSize: pageSize), selectionMode, preserveAcrossPages)
    {
    }

    public async Task<ViewSnapshot> LoadAsync(CancellationToken ct = default)
        => await RefreshAsync(State.Query, selectionChanged: false, ct).ConfigureAwait(false);

    public Task<ViewSnapshot> RefreshAsync(CancellationToken ct = default)
        => LoadAsync(ct);

    public Task<ViewSnapshot> SetQueryAsync(ViewQuery query, CancellationToken ct = default)
    {
        if (query is null) throw new ArgumentNullException(nameof(query));
        if (query.Page < 0 || query.PageSize <= 0)
            return Task.FromResult(FailureSnapshot(ViewReadStatus.InvalidQuery, "invalid-page"));
        return RefreshAsync(query, selectionChanged: true, ct);
    }

    public Task<ViewSnapshot> SetDataSetAsync(string dataSet, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dataSet))
            throw new ArgumentException("DataSet is required.", nameof(dataSet));
        _selection.Clear();
        return RefreshAsync(State.Query with
        {
            DataSet = dataSet.Trim(), Search = null, Filters = null,
            Sorts = null, Page = 0, Cursor = null, ParentId = null
        }, selectionChanged: false, ct);
    }

    public Task<ViewSnapshot> MovePageAsync(ViewPageMove move, CancellationToken ct = default)
    {
        var page = State.Query.Page;
        if (move == ViewPageMove.First) page = 0;
        else if (move == ViewPageMove.Previous) page = Math.Max(0, page - 1);
        else if (move == ViewPageMove.Next)
        {
            if (Current?.Page.PageCount is > 0 && State.Query.Page >= Current.Page.PageCount - 1)
                return Task.FromResult(Current);
            page += 1;
        }
        else if (move == ViewPageMove.Last && Current?.Page.PageCount is > 0)
            page = Current.Page.PageCount - 1;
        return SetQueryAsync(State.Query with { Page = page }, ct);
    }

    public void Select(string id)
    {
        _selection.Select(id);
        SyncSelection();
    }

    public void Exclude(string id)
    {
        _selection.Exclude(id);
        SyncSelection();
    }

    public void ClearSelection()
    {
        _selection.Clear();
        SyncSelection();
    }

    public void SelectPage(ViewPage page)
    {
        _selection.SelectPage(page);
        SyncSelection();
    }

    public void SelectCurrentPage()
    {
        if (Current is not null) SelectPage(Current.Page);
    }

    public void SelectMatchingQuery()
    {
        _selection.SelectMatchingQuery(State.Query);
        SyncSelection();
    }

    private async Task<ViewSnapshot> RefreshAsync(
        ViewQuery query,
        bool selectionChanged,
        CancellationToken ct)
    {
        if (selectionChanged) _selection.OnQueryChanged(query);
        State.Query = query;
        var requestVersion = ++_refreshVersion;

        var unsupported = Capabilities.FindUnsupported(query);
        ViewPage page;
        if (unsupported.Count > 0)
        {
            page = ViewPage.Failure(ViewReadStatus.UnsupportedQuery, query.Page,
                "unsupported:" + string.Join(",", unsupported));
        }
        else
        {
            try
            {
                page = await _source.QueryAsync(query, ct).ConfigureAwait(false)
                    ?? ViewPage.Failure(ViewReadStatus.Unavailable, query.Page, "null-view-page");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                page = ViewPage.Failure(ViewReadStatus.Unavailable, query.Page,
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

        if (requestVersion != _refreshVersion)
            return new ViewSnapshot(query, page, Selection, Capabilities, true);

        if (page.PageCount > 0 && query.Page >= page.PageCount
            && (page.TotalCount.HasValue || page.Page != query.Page))
        {
            var clamped = query with { Page = page.PageCount - 1 };
            try
            {
                page = await _source.QueryAsync(clamped, ct).ConfigureAwait(false)
                    ?? ViewPage.Failure(ViewReadStatus.Unavailable, clamped.Page, "null-view-page");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                page = ViewPage.Failure(ViewReadStatus.Unavailable, clamped.Page,
                    ex.GetType().Name + ": " + ex.Message);
            }
            query = clamped;
        }

        // 旧请求即使后返回，也不能覆盖较新的查询条件或发布混合快照。
        if (requestVersion != _refreshVersion)
        {
            return new ViewSnapshot(query, page, Selection, Capabilities, true);
        }

        State.Query = query with { Page = page.Page };
        SyncSelection();
        Current = new ViewSnapshot(State.Query, page, Selection, Capabilities,
            page.Status == ViewReadStatus.Stale);
        return Current;
    }

    private void SyncSelection()
    {
        State.Selection = Selection;
        if (Current is not null)
            Current = Current with { Selection = State.Selection };
    }

    private ViewSnapshot FailureSnapshot(ViewReadStatus status, string diagnostic)
    {
        _refreshVersion++;
        var page = ViewPage.Failure(status, State.Query.Page, diagnostic);
        State.Query = State.Query with { Page = 0 };
        Current = new ViewSnapshot(State.Query, page, Selection, Capabilities);
        return Current;
    }
}
