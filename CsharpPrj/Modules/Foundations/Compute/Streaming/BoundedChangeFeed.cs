namespace Modules.Compute.Streaming;

/// <summary>
/// 有界变更流的归档出口：窗口弹出条目时逐条通知。
/// <para>被弹出的批不得静默消失（信息单调性：允许截断遥测窗口，但被删条目必须落到只增历史）。
/// 实现方决定落到哪里（持久化日志/外部账）；本层不猜。</para>
/// </summary>
public interface IChangeFeedArchive<in TBatch>
{
    void Archive(long sequence, TBatch batch);
}

/// <summary>
/// 计数型归档出口（计数 + 可选转发，唯一实现）：累计被弹出的条数，并可以把它继续交给真正的
/// 持久化 sink。
/// <para>宿主未注入真正归档时只计数，被丢弃的量因此可观测；<see cref="DiscardedCount"/> &gt; 0
/// 即说明历史已被截断且没有持久化副本——这是可见的降级，不是无痕丢弃。</para>
/// </summary>
public sealed class CountingChangeFeedArchive<TBatch> : IChangeFeedArchive<TBatch>
{
    private readonly IChangeFeedArchive<TBatch>? _sink;
    private long _discarded;

    /// <param name="sink">可选的转发目标（持久化历史）；为空时只计数。</param>
    public CountingChangeFeedArchive(IChangeFeedArchive<TBatch>? sink = null) => _sink = sink;

    public long DiscardedCount => Interlocked.Read(ref _discarded);

    public void Archive(long sequence, TBatch batch)
    {
        Interlocked.Increment(ref _discarded);
        _sink?.Archive(sequence, batch);
    }
}

/// <summary>一条带序号的变更条目（序号由流分配，单调递增，从 1 开始）。</summary>
public readonly record struct ChangeFeedEntry<TBatch>(long Sequence, TBatch Batch);

/// <summary>一次拉取的结果：下一游标 + 本次条目 + 是否因历史截断而降级为整量重读。</summary>
public readonly record struct ChangeFeedRead<TBatch>(
    long NextCursor,
    IReadOnlyList<ChangeFeedEntry<TBatch>> Entries,
    bool Truncated)
{
    public bool IsEmpty => Entries.Count == 0 && !Truncated;

    public static ChangeFeedRead<TBatch> Empty(long cursor) =>
        new(cursor, Array.Empty<ChangeFeedEntry<TBatch>>(), false);
}

/// <summary>
/// 有界游标变更流（单写多读、可回放、有界）：发布一条批 → 每个消费者各持游标拉取。
/// <para>窗口满了只弹最老的批，并逐条交给 <see cref="IChangeFeedArchive{TBatch}"/>；
/// 慢消费者游标落到窗口之前时，<see cref="Read"/> 返回 <c>Truncated=true</c> 并累计
/// <see cref="Truncations"/> —— 截断可见，不静默丢事件。</para>
/// <para>主线程发布/拉取，非线程安全；归档回调在发布线程内同步执行。</para>
/// </summary>
public sealed class BoundedChangeFeed<TBatch>
{
    private readonly Queue<ChangeFeedEntry<TBatch>> _entries = new();
    private readonly IChangeFeedArchive<TBatch> _archive;
    private readonly int _historyDepth;

    private long _head;
    private long _truncations;

    /// <param name="historyDepth">保留批数上限（&gt; 0）。</param>
    /// <param name="archive">弹出条目的归档出口；不得为 null（无归档意图请显式传
    /// <see cref="CountingChangeFeedArchive{TBatch}"/>，让丢弃量可见）。</param>
    public BoundedChangeFeed(int historyDepth, IChangeFeedArchive<TBatch> archive)
    {
        if (historyDepth <= 0)
            throw new ArgumentOutOfRangeException(nameof(historyDepth), "历史容量必须为正");

        _historyDepth = historyDepth;
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
    }

    /// <summary>已发布的最大序号。</summary>
    public long Head => _head;

    /// <summary>保留的历史批上限。</summary>
    public int HistoryDepth => _historyDepth;

    /// <summary>被截断的次数（慢消费者触发整量重读的计数，只读诊断）。</summary>
    public long Truncations => _truncations;

    /// <summary>当前仍保留的批数（只读诊断）。</summary>
    public int RetainedEntries => _entries.Count;

    /// <summary>订阅：游标落在当前头，只收到此后发布的批。</summary>
    public long Subscribe() => _head;

    /// <summary>发布一条批。序号由发布方给，必须是 <c>Head + 1</c>（连续单调；不连续即抛，不静默补号）。</summary>
    public void Publish(long sequence, TBatch batch)
    {
        if (sequence != _head + 1)
            throw new ArgumentOutOfRangeException(nameof(sequence),
                $"变更批序号必须连续：期望 {_head + 1}，实际 {sequence}");

        _head = sequence;
        _entries.Enqueue(new ChangeFeedEntry<TBatch>(sequence, batch));

        while (_entries.Count > _historyDepth)
        {
            var evicted = _entries.Dequeue();
            _archive.Archive(evicted.Sequence, evicted.Batch);
        }
    }

    /// <summary>
    /// 按游标拉取后继批（可重复拉取，同一游标结果相同）。
    /// 游标落后于保留窗口 ⇒ <c>Truncated=true</c> 且不返回条目。
    /// </summary>
    public ChangeFeedRead<TBatch> Read(long cursor, int maxBatches = 16)
    {
        if (cursor < 0)
            throw new ArgumentOutOfRangeException(nameof(cursor), "游标序号不得为负");
        if (maxBatches <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBatches), "单次拉取上限必须为正");

        // 游标已到头部（或超前，例如换了世界实例）：无事可做，钳回头部。
        if (cursor >= _head)
            return ChangeFeedRead<TBatch>.Empty(_head);

        long oldest = _entries.Count > 0 ? _entries.Peek().Sequence : _head + 1;
        if (cursor + 1 < oldest)
        {
            _truncations++;
            return new ChangeFeedRead<TBatch>(_head, Array.Empty<ChangeFeedEntry<TBatch>>(), true);
        }

        var list = new List<ChangeFeedEntry<TBatch>>(Math.Min(maxBatches, _entries.Count));
        long next = cursor;
        foreach (var entry in _entries)
        {
            if (entry.Sequence <= cursor) continue;

            list.Add(entry);
            next = entry.Sequence;
            if (list.Count >= maxBatches) break;
        }

        return new ChangeFeedRead<TBatch>(next, list, false);
    }
}
