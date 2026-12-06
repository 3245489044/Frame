using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DataCenter.Protocol.Records;

namespace DataCenter.DataView;

public enum DataViewPageMove
{
    First,
    Previous,
    Next,
    Last
}

/// <summary>页面/区域作用域的视图会话；不是全局静态状态，不包含草稿或写命令。</summary>
public sealed class DataViewSession
{
    private readonly IRecordQuerySource _source;
    private readonly RecordCatalog _catalog;

    public DataViewState State { get; }
    public IReadOnlyList<RecordDomainDescriptor> Domains => _catalog.FindAll();

    public DataViewSession(
        IRecordQuerySource source,
        string domain,
        int pageSize = 100,
        RecordCatalog? catalog = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        if (pageSize <= 0) throw new ArgumentOutOfRangeException(nameof(pageSize));
        State = new DataViewState(domain, pageSize);
        _catalog = catalog ?? new RecordCatalog(Array.Empty<RecordDomainDescriptor>());
    }

    public async Task<DataViewSnapshot> LoadAsync(CancellationToken ct = default)
    {
        RecordPage page;
        try
        {
            page = await _source.QueryAsync(State.ToQuery(), ct).ConfigureAwait(false)
                ?? RecordPage.Failure(RecordReadStatus.Unavailable, State.Page, "empty-query-result");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            page = RecordPage.Failure(RecordReadStatus.Unavailable, State.Page,
                ex.GetType().Name + ": " + ex.Message);
        }

        State.Page = page.Page;
        State.LastQueryRevision = page.Revision ?? State.LastQueryRevision;
        PruneSelectionToDomain();
        return Snapshot(page);
    }

    public Task<DataViewSnapshot> SetFilterAsync(string? filter, CancellationToken ct = default)
    {
        State.Filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
        State.Page = 0;
        return LoadAsync(ct);
    }

    public Task<DataViewSnapshot> SetSortAsync(
        string? sortKey, bool descending = false, CancellationToken ct = default)
    {
        State.SortKey = string.IsNullOrWhiteSpace(sortKey) ? null : sortKey.Trim();
        State.Descending = descending;
        State.Page = 0;
        return LoadAsync(ct);
    }

    public Task<DataViewSnapshot> SetPageSizeAsync(int pageSize, CancellationToken ct = default)
    {
        if (pageSize <= 0) throw new ArgumentOutOfRangeException(nameof(pageSize));
        State.PageSize = pageSize;
        State.Page = 0;
        return LoadAsync(ct);
    }

    public async Task<DataViewSnapshot> SetDomainAsync(string domain, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(domain)) throw new ArgumentException("Domain is required.", nameof(domain));
        State.Domain = domain.Trim();
        State.Filter = null;
        State.SortKey = null;
        State.Descending = false;
        State.Page = 0;
        State.FocusedKey = null;
        State.LastQueryRevision = null;
        State.ClearSelected();
        return await LoadAsync(ct).ConfigureAwait(false);
    }

    public async Task<DataViewSnapshot> MovePageAsync(
        DataViewPageMove move, CancellationToken ct = default)
    {
        if (move == DataViewPageMove.First) State.Page = 0;
        else if (move == DataViewPageMove.Previous) State.Page = Math.Max(0, State.Page - 1);
        else if (move == DataViewPageMove.Next) State.Page += 1;
        // Last：先取总数；内存源会夹取越界页，因此直接请求一个足够大的页码不可靠。
        // 这里由 LoadAsync 用源返回的 PageCount 收敛，再装载末页。
        if (move == DataViewPageMove.Last)
        {
            var probe = await LoadAsync(ct).ConfigureAwait(false);
            if (probe.Page.PageCount <= 0) return probe;
            State.Page = probe.Page.PageCount - 1;
        }

        return await LoadAsync(ct).ConfigureAwait(false);
    }

    public bool ToggleSelected(RecordId id)
    {
        if (id.Domain != State.Domain) return false;
        if (!State.RemoveSelected(id)) State.AddSelected(id);
        return true;
    }

    public void SelectCurrentPage(RecordPage page)
    {
        foreach (var id in page.Groups.SelectMany(g => g.Rows).Select(r => r.Id))
        {
            if (id.Domain == State.Domain) State.AddSelected(id);
        }
    }

    public void ClearSelection() => State.ClearSelected();

    public IReadOnlyList<RecordId> SelectedIds()
        => State.SelectedItems.Where(id => id.Domain == State.Domain).ToArray();

    private void PruneSelectionToDomain()
    {
        foreach (var id in State.SelectedItems.Where(id => id.Domain != State.Domain).ToArray())
            State.RemoveSelected(id);
    }

    private DataViewSnapshot Snapshot(RecordPage page)
        => new(State, page, State.Selected.ToHashSet(), Domains);
}
