namespace Share.DataSlice;

/// <summary>只读出口实现：唯一查询实现在 <see cref="SliceQuery"/>。</summary>
public sealed class SliceReader : ISliceReader
{
    private readonly ISliceReadStore _store;

    public SliceReader(ISliceReadStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public IReadOnlyList<ChangeRecord> Changes(long fromExclusive, long toInclusive)
        => SliceQuery.Changes(_store, fromExclusive, toInclusive);

    public IReadOnlyList<ChangeRecord> History(string table, string key)
        => SliceQuery.History(_store, table, key);

    public SliceState StateAt(string table, string key, long seq)
        => SliceQuery.StateAt(_store, table, key, seq);

    public SliceDiff Diff(long fromExclusive, long toInclusive)
        => SliceQuery.Diff(_store, fromExclusive, toInclusive);

    public IReadOnlyList<ChangeRecord> Timeline(string scopeName)
        => SliceQuery.Timeline(_store, scopeName);

    public SliceMaterializeResult Materialize(long seq, ISliceMaterializeSink sink)
        => SliceQuery.Materialize(_store, seq, sink);
}
