using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Modules.Concurrency.Settlement;

/// <summary>
/// **调用结算登记面**（进程内、只读消费）—— 结算闸门之外的宿主侧数据面：
/// 回答「当前有没有在飞调用、它最后一次推进是什么时候、哪些调用被抛弃」。
/// <para>
/// 纪律：
/// ① 写者唯一 = <see cref="CallScope"/>（经 <see cref="RunCallSettlementGate"/> 创建），读侧只拿快照（不暴露租约）；
/// ② 有界：每作用域保留最近 <see cref="RetainedRoundsPerRun"/> 轮结算快照，全局保留最近 <see cref="MaxRuns"/> 个作用域；
/// ③ 进程退出即空（**不持久化**）：未结算的在飞调用属耐久性缺口，由 <see cref="HasOutstanding"/> 在诊断扫描中可见化；
/// ④ 线程安全（并行执行腿共用）。
/// </para>
/// </summary>
public sealed class CallSettlementRegistry
{
    /// <summary>进程共享登记面（测试可自建实例隔离）。</summary>
    public static CallSettlementRegistry Shared { get; } = new();

    /// <summary>每个作用域保留的已结算轮数（超出淘汰最小轮号）。</summary>
    public const int RetainedRoundsPerRun = 8;

    /// <summary>全局保留的作用域数（超出淘汰最久未更新者）。</summary>
    public const int MaxRuns = 64;

    private readonly ConcurrentDictionary<string, Entry> _runs = new(StringComparer.Ordinal);
    private long _touch;

    private sealed class Entry
    {
        public CallScopeSnapshot? Live;
        public readonly ConcurrentDictionary<int, CallScopeSnapshot> Settled = new();
        public long Touched;
    }

    /// <summary>当前在飞的调用总数（全部作用域；0 = 无在飞调用）。</summary>
    public int OutstandingTotal
    {
        get
        {
            var total = 0;
            foreach (var entry in _runs.Values)
                total += entry.Live?.OutstandingCount ?? 0;
            return total;
        }
    }

    /// <summary>该作用域当前是否存在在飞调用。</summary>
    public bool HasOutstanding(string? runId)
        => !string.IsNullOrWhiteSpace(runId) && TryGet(runId, out var s) && s.HasOutstanding;

    /// <summary>读取该作用域的调用事实（优先未结算轮；无未结算轮 ⇒ 最近一轮已结算快照）。</summary>
    public bool TryGet(string? runId, out CallScopeSnapshot snapshot)
    {
        snapshot = null!;
        if (string.IsNullOrWhiteSpace(runId) || !_runs.TryGetValue(runId!, out var entry)) return false;
        if (entry.Live is { } live)
        {
            snapshot = live;
            return true;
        }

        var latest = -1;
        CallScopeSnapshot? picked = null;
        foreach (var pair in entry.Settled)
        {
            if (pair.Key <= latest) continue;
            latest = pair.Key;
            picked = pair.Value;
        }

        if (picked is null) return false;
        snapshot = picked;
        return true;
    }

    /// <summary>读取指定轮的事实（未结算优先，其次已结算）。</summary>
    public bool TryGetRound(string? runId, int round, out CallScopeSnapshot snapshot)
    {
        snapshot = null!;
        if (string.IsNullOrWhiteSpace(runId) || !_runs.TryGetValue(runId!, out var entry)) return false;
        if (entry.Live is { Round: var liveRound } live && liveRound == round)
        {
            snapshot = live;
            return true;
        }

        if (!entry.Settled.TryGetValue(round, out var settled)) return false;
        snapshot = settled;
        return true;
    }

    /// <summary>该作用域全部已结算轮的抛弃调用（诊断/上报用；只读副本）。</summary>
    public IReadOnlyList<CallRecord> AbandonedOf(string? runId)
    {
        if (string.IsNullOrWhiteSpace(runId) || !_runs.TryGetValue(runId!, out var entry))
            return Array.Empty<CallRecord>();
        var list = new List<CallRecord>();
        foreach (var settled in entry.Settled.Values)
            if (settled.Settlement is { } s)
                list.AddRange(s.Abandoned);
        return list;
    }

    /// <summary>全部作用域的键（诊断用）。</summary>
    public IReadOnlyCollection<string> RunIds => new List<string>(_runs.Keys);

    /// <summary>清空（测试隔离；运行期禁调用）。</summary>
    public void Reset() => _runs.Clear();

    /// <summary>发布一轮的事实（**唯一写入口**；本程序集内可见）。</summary>
    internal void Publish(CallScopeSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.RunId)) return;
        var entry = _runs.GetOrAdd(snapshot.RunId, static _ => new Entry());
        if (snapshot.IsSealed)
        {
            entry.Settled[snapshot.Round] = snapshot;
            // 结算快照取代未结算视图：否则 Live 会永久显示「仍有在飞调用」（假在飞 = 判活误判）。
            if (entry.Live is { } live && live.Round == snapshot.Round) entry.Live = null;
        }
        else
        {
            entry.Live = snapshot;
        }

        entry.Touched = System.Threading.Interlocked.Increment(ref _touch);
        Prune(entry);
        PruneRuns();
    }

    private static void Prune(Entry entry)
    {
        if (entry.Settled.Count <= RetainedRoundsPerRun) return;
        var rounds = new List<int>(entry.Settled.Keys);
        rounds.Sort();
        for (var i = 0; i < rounds.Count - RetainedRoundsPerRun; i++)
            entry.Settled.TryRemove(rounds[i], out _);
    }

    private void PruneRuns()
    {
        if (_runs.Count <= MaxRuns) return;
        var victims = new List<KeyValuePair<string, long>>(_runs.Count);
        foreach (var pair in _runs) victims.Add(new(pair.Key, pair.Value.Touched));
        victims.Sort(static (a, b) => a.Value.CompareTo(b.Value));
        for (var i = 0; i < victims.Count - MaxRuns; i++)
            _runs.TryRemove(victims[i].Key, out _);
    }
}
