namespace Share.DataSlice;

/// <summary>
/// 内存载体：测试/干跑默认实现。写口仍只在 <see cref="SliceAppender"/>（本类不提供覆盖写当前状态的 API）。
/// </summary>
public sealed class InMemorySliceStore : ISliceStore
{
    private readonly object _sync = new();
    private readonly List<ChangeRecord> _changes = new();
    private readonly Dictionary<ContentId, (string Codec, byte[] Data)> _blobs = new();
    private readonly Dictionary<(string Table, string Key), SliceHeadRecord> _heads = new();
    private readonly List<CommitRecord> _commits = new();
    private readonly List<SliceRef> _refs = new();
    private readonly List<GapRecord> _gaps = new();
    private readonly List<AnchorRecord> _anchors = new();
    private readonly HashSet<(string Scope, string Name)> _refKeys = new();
    private long _maxSeq;

    public bool HasBlob(ContentId id)
    {
        lock (_sync) { return _blobs.ContainsKey(id); }
    }

    public byte[]? GetBlob(ContentId id)
    {
        lock (_sync) { return _blobs.TryGetValue(id, out var blob) ? blob.Data : null; }
    }

    public IReadOnlyList<ChangeRecord> GetChanges(long seqLoExclusive, long seqHiInclusive)
    {
        lock (_sync)
        {
            return _changes
                .Where(c => c.Seq > seqLoExclusive && c.Seq <= seqHiInclusive)
                .OrderBy(c => c.Seq)
                .ToList();
        }
    }

    public IReadOnlyList<ChangeRecord> GetHistory(string table, string key)
    {
        lock (_sync)
        {
            return _changes
                .Where(c => string.Equals(c.Table, table, StringComparison.Ordinal)
                            && string.Equals(c.Key, key, StringComparison.Ordinal))
                .OrderBy(c => c.Seq)
                .ToList();
        }
    }

    public SliceHeadRecord? GetHead(string table, string key)
    {
        lock (_sync) { return _heads.TryGetValue((table, key), out var head) ? head : null; }
    }

    public IReadOnlyList<CommitRecord> GetCommits()
    {
        lock (_sync) { return _commits.ToList(); }
    }

    public IReadOnlyList<SliceRef> GetRefs()
    {
        lock (_sync) { return _refs.ToList(); }
    }

    public IReadOnlyList<GapRecord> GetGaps()
    {
        lock (_sync) { return _gaps.ToList(); }
    }

    public IReadOnlyList<AnchorRecord> GetAnchors()
    {
        lock (_sync) { return _anchors.ToList(); }
    }

    public long GetMaxSeq()
    {
        lock (_sync) { return _maxSeq; }
    }

    public void PutBlob(ContentId id, string codec, byte[] data)
    {
        lock (_sync)
        {
            if (!_blobs.ContainsKey(id)) _blobs[id] = (codec, data);
        }
    }

    public long AppendChange(
        string commitId,
        string sourceKey,
        string table,
        string key,
        ChangeOp op,
        ContentId? prev,
        ContentId? next,
        long bytes,
        DateTimeOffset at,
        string? causeJson)
    {
        lock (_sync)
        {
            var seq = ++_maxSeq;
            _changes.Add(new ChangeRecord(seq, commitId, sourceKey, table, key, op, prev, next, bytes, at, causeJson));
            return seq;
        }
    }

    public void SetHead(string table, string key, ContentId? hash, long seq)
    {
        lock (_sync) { _heads[(table, key)] = new SliceHeadRecord(seq, hash); }
    }

    public void AppendCommit(CommitRecord commit)
    {
        lock (_sync) { _commits.Add(commit); }
    }

    public void AppendRef(SliceRef reference)
    {
        lock (_sync)
        {
            if (!_refKeys.Add((reference.Scope, reference.Name)))
            {
                throw new InvalidOperationException(
                    $"切片引用重复登记：scope='{reference.Scope}' name='{reference.Name}'（ref 只增不改）。");
            }

            _refs.Add(reference);
        }
    }

    public void AppendGap(GapRecord gap)
    {
        lock (_sync) { _gaps.Add(gap); }
    }

    public void AppendAnchor(AnchorRecord anchor)
    {
        lock (_sync) { _anchors.Add(anchor); }
    }
}
