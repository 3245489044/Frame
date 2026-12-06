using System.Collections.Generic;
using DataCenter.Protocol.Records;

namespace DataCenter.DataView;

public sealed class DataViewState
{
    public string Domain { get; internal set; }
    public string? Filter { get; internal set; }
    public string? SortKey { get; internal set; }
    public bool Descending { get; internal set; }
    public int Page { get; internal set; }
    public int PageSize { get; internal set; }
    public string? FocusedKey { get; internal set; }
    public string? LastQueryRevision { get; internal set; }
    public IReadOnlySet<RecordId> Selected => _selected;
    private readonly HashSet<RecordId> _selected = new();

    internal DataViewState(string domain, int pageSize)
    {
        Domain = domain;
        PageSize = pageSize;
    }

    internal bool AddSelected(RecordId id) => _selected.Add(id);
    internal bool RemoveSelected(RecordId id) => _selected.Remove(id);
    internal void ClearSelected() => _selected.Clear();
    internal int SelectedCount => _selected.Count;
    internal IEnumerable<RecordId> SelectedItems => _selected;

    internal RecordQuery ToQuery() => new(
        Domain,
        Filter,
        SortKey: SortKey,
        Descending: Descending,
        Page: Page,
        PageSize: PageSize);
}
