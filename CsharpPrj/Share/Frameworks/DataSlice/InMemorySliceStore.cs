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
    private readonly List<CoverageGapRecord> _coverageGaps = new();
    private readonly List<AnchorRecord> _anchors = new();
    private readonly HashSet<(string Scope, string Name)> _refKeys = new();
    private long _maxSeq;
    private long _commitOrdinal;
    private int _atomicDepth;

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

    public CommitRecord? GetCommit(string commitId)
    {
        lock (_sync)
        {
            foreach (var commit in _commits)
            {
                if (string.Equals(commit.CommitId, commitId, StringComparison.Ordinal)) return commit;
            }

            return null;
        }
    }

    public IReadOnlyList<SliceRef> GetRefs()
    {
        lock (_sync) { return _refs.ToList(); }
    }

    public IReadOnlyList<GapRecord> GetGaps()
    {
        lock (_sync) { return _gaps.ToList(); }
    }

    /// <summary>覆盖缺口登记：同 (源,表,执行) 只保留一行，重复观测递增计数（不写 seq）。</summary>
    public void UpsertCoverageGap(CoverageGapRecord gap)
    {
        ArgumentNullException.ThrowIfNull(gap);
        lock (_sync)
        {
            var runId = gap.RunId ?? string.Empty;
            for (var i = 0; i < _coverageGaps.Count; i++)
            {
                var existing = _coverageGaps[i];
                if (!string.Equals(existing.Source, gap.Source, StringComparison.Ordinal)
                    || !string.Equals(existing.Table, gap.Table, StringComparison.Ordinal)
                    || !string.Equals(existing.RunId ?? string.Empty, runId, StringComparison.Ordinal))
                {
                    continue;
                }

                _coverageGaps[i] = existing with
                {
                    LastSeenAt = gap.LastSeenAt,
                    CommitId = gap.CommitId,
                    Cause = gap.Cause,
                    OccurrenceCount = existing.OccurrenceCount + 1,
                };
                return;
            }

            _coverageGaps.Add(gap with { RunId = runId, OccurrenceCount = Math.Max(1, gap.OccurrenceCount) });
        }
    }

    public IReadOnlyList<CoverageGapRecord> GetCoverageGaps()
    {
        lock (_sync) { return _coverageGaps.ToList(); }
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
        string? causeJson,
        SliceCoordinates? coordinates = null)
    {
        lock (_sync)
        {
            var seq = ++_maxSeq;
            _changes.Add(new ChangeRecord(
                seq, commitId, sourceKey, table, key, op, prev, next, bytes, at, causeJson, coordinates));
            return seq;
        }
    }

    public void SetHead(string table, string key, ContentId? hash, long seq)
    {
        lock (_sync) { _heads[(table, key)] = new SliceHeadRecord(seq, hash); }
    }

    public void AppendCommit(CommitRecord commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        lock (_sync) { _commits.Add(commit); }
    }

    /// <summary>提交序号（内存载体：进程内单调）。</summary>
    public long ReserveCommitOrdinal()
    {
        lock (_sync) { return ++_commitOrdinal; }
    }

    /// <summary>原子写批（内存载体：快照 + 失败回滚）。</summary>
    public void ExecuteAtomic(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_sync)
        {
            if (_atomicDepth > 0)
            {
                _atomicDepth++;
                try { action(); }
                finally { _atomicDepth--; }
                return;
            }

            var changes = new List<ChangeRecord>(_changes);
            var blobs = new Dictionary<ContentId, (string Codec, byte[] Data)>(_blobs);
            var heads = new Dictionary<(string Table, string Key), SliceHeadRecord>(_heads);
            var commits = new List<CommitRecord>(_commits);
            var refs = new List<SliceRef>(_refs);
            var gaps = new List<GapRecord>(_gaps);
            var coverageGaps = new List<CoverageGapRecord>(_coverageGaps);
            var anchors = new List<AnchorRecord>(_anchors);
            var refKeys = new HashSet<(string Scope, string Name)>(_refKeys);
            var maxSeq = _maxSeq;
            var ordinal = _commitOrdinal;

            _atomicDepth = 1;
            try
            {
                action();
                _atomicDepth = 0;
            }
            catch
            {
                _changes.Clear();
                _changes.AddRange(changes);
                _blobs.Clear();
                foreach (var pair in blobs) _blobs[pair.Key] = pair.Value;
                _heads.Clear();
                foreach (var pair in heads) _heads[pair.Key] = pair.Value;
                _commits.Clear();
                _commits.AddRange(commits);
                _refs.Clear();
                _refs.AddRange(refs);
                _gaps.Clear();
                _gaps.AddRange(gaps);
                _coverageGaps.Clear();
                _coverageGaps.AddRange(coverageGaps);
                _anchors.Clear();
                _anchors.AddRange(anchors);
                _refKeys.Clear();
                foreach (var key in refKeys) _refKeys.Add(key);
                _maxSeq = maxSeq;
                _commitOrdinal = ordinal;
                _atomicDepth = 0;
                throw;
            }
        }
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
