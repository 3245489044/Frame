#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace Common.Diagnostics;

/// <summary>
/// UI 线程阻塞归因（ambient，只读观测）。
/// <para>
/// 问题：<c>uiStall</c> 只能报「UI 被连续占用 524ms」，不能回答「被谁占用」。
/// 本类提供唯一的作用域入口：已知的同步成本点（诊断落盘、DXGI 采样等）用 <see cref="Begin"/> 包住，
/// 结束时把「线程 / 站点 / 起止 / 耗时」记入有界环形表；<see cref="TrySummarize"/> 在阻塞窗口内按站点聚合，
/// 给出总耗时最大的来源。不参与任何业务判定，也不改变调用顺序。
/// </para>
/// <para>
/// 有界：环形表容量固定，写满覆盖最旧记录；不分配长驻集合。读侧（阻塞发生时）才做聚合，
/// 且只在超阈值时调用，正常路径仅付出一次 tick 与一次数组写。
/// </para>
/// </summary>
public static class UiBlockAttribution
{
    /// <summary>环形表容量（有界；只保留最近若干次同步成本，足够覆盖一次阻塞窗口）。</summary>
    private const int Capacity = 256;

    private static readonly object Gate = new();
    private static readonly BlockRecord[] Ring = new BlockRecord[Capacity];
    private static int _next;
    private static long _recorded;

    /// <summary>一次同步成本记录（线程 id + 站点 + 起止毫秒 + 耗时）。</summary>
    public readonly record struct BlockRecord(int ThreadId, string? Site, long StartMs, long EndMs, long DurationMs);

    /// <summary>阻塞窗口内某站点的聚合结果。</summary>
    public readonly record struct SiteSummary(string Site, int Count, long TotalMs, long MaxMs);

    /// <summary>累计记录数（判据：正常路径应随日志/采样线性增长；为 0 说明没接线）。</summary>
    public static long RecordedCount => Interlocked.Read(ref _recorded);

    /// <summary>进入一个归因作用域；Dispose 时落一条记录（耗时 ≤0 不记）。</summary>
    public static IDisposable Begin(string site)
        => new Scope(string.IsNullOrEmpty(site) ? "unknown" : site,
            Environment.CurrentManagedThreadId, Environment.TickCount64);

    /// <summary>
    /// 聚合 <paramref name="threadId"/> 上、与 [<paramref name="fromMs"/>, <paramref name="toMs"/>] 有重叠的记录，
    /// 返回总耗时最大的站点。无任何重叠记录 ⇒ false（调用方必须显式写 unattributed，不得静默留空）。
    /// </summary>
    public static bool TrySummarize(int threadId, long fromMs, long toMs, out SiteSummary summary)
    {
        summary = default;
        if (toMs < fromMs) return false;

        var bucket = new Dictionary<string, (int Count, long Total, long Max)>(StringComparer.Ordinal);
        lock (Gate)
        {
            for (var i = 0; i < Capacity; i++)
            {
                var record = Ring[i];
                if (record.Site is null) continue;
                if (record.ThreadId != threadId) continue;
                if (record.EndMs < fromMs || record.StartMs > toMs) continue;
                bucket.TryGetValue(record.Site, out var agg);
                agg.Count++;
                agg.Total += record.DurationMs;
                if (record.DurationMs > agg.Max) agg.Max = record.DurationMs;
                bucket[record.Site] = agg;
            }
        }

        if (bucket.Count == 0) return false;

        var best = new SiteSummary("unattributed", 0, 0, 0);
        foreach (var pair in bucket)
        {
            if (pair.Value.Total > best.TotalMs)
                best = new SiteSummary(pair.Key, pair.Value.Count, pair.Value.Total, pair.Value.Max);
        }
        summary = best;
        return best.Count > 0;
    }

    private static void Record(BlockRecord record)
    {
        lock (Gate)
        {
            Ring[_next] = record;
            _next = (_next + 1) % Capacity;
        }
        Interlocked.Increment(ref _recorded);
    }

    private readonly struct Scope : IDisposable
    {
        private readonly string _site;
        private readonly int _threadId;
        private readonly long _startMs;

        internal Scope(string site, int threadId, long startMs)
        {
            _site = site;
            _threadId = threadId;
            _startMs = startMs;
        }

        public void Dispose()
        {
            var end = Environment.TickCount64;
            var duration = end - _startMs;
            // 0ms 记录对归因无信息量，且会让高频短调用淹没长阻塞；只保留有耗时的记录。
            if (duration <= 0) return;
            Record(new BlockRecord(_threadId, _site, _startMs, end, duration));
        }
    }
}
