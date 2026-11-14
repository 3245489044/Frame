#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Foundations.Collections.Keyed;

/// <summary>
/// 队列计数快照（可复算判据：<c>Enqueued = Consumed + Stale + Removed + Superseded + Count</c>）。
/// <para><see cref="StrandedWakeups"/> 恒 0 = 「执行期入队必被唤醒」的结构性判据：
/// 它只在「退出点仍有存量、且登记过唤醒请求，却没有可用唤醒出口」时递增。</para>
/// </summary>
/// <param name="Enqueued">登记次数（新键 + 覆盖已有键，含 merge 新建）。</param>
/// <param name="Consumed">被 <see cref="VersionedKeyedQueue{TKey,TEntry}.TryConsumeIfLatest"/> 取走并执行的条目数。</param>
/// <param name="Stale">遍历时判定为过期版本而丢弃的次数（条目本身留给更新版本）。</param>
/// <param name="Removed">经 <see cref="VersionedKeyedQueue{TKey,TEntry}.TryRemove"/> 显式摘除的条目数。</param>
/// <param name="Superseded">被同键新版本覆盖掉的登记数（latest-wins 的覆盖事实）。</param>
/// <param name="DrainRounds">完成的顶层 drain 轮数（重入不计入）。</param>
/// <param name="ReentrantDrains">执行期重入 drain 的次数（旧实现这类调用被静默丢弃）。</param>
/// <param name="ResidualWakeups">退出点因「存量 + 唤醒请求」而补发的唤醒次数。</param>
/// <param name="StrandedWakeups">退出点本应唤醒但无唤醒出口的次数（装配缺口，恒 0 才算接通）。</param>
public readonly record struct KeyedQueueStats(
    long Enqueued,
    long Consumed,
    long Stale,
    long Removed,
    long Superseded,
    long DrainRounds,
    long ReentrantDrains,
    long ResidualWakeups,
    long StrandedWakeups);

/// <summary>
/// 版本化键去重队列（L1 单源）：以键为单位的 latest-wins 队列。
/// <para>同键重复注册仅保留最新版本（旧版本在消费时经 <see cref="TryConsumeIfLatest"/> 判定为过期而丢弃），
/// 供串行单消费者取快照遍历执行最新版本。</para>
/// <para>锁语义：注册/合并/读取/移除/版本校验共用 <c>_gate</c>。无锁版的「先读版本再无条件移除」
/// 在并发下会把期间新注册的版本一并移除（丢失最新请求），故本件只保留加锁形态；单线程调用序列下
/// 锁不改变任何一步的语句与结果。</para>
/// <para>唤醒协议（执行期入队必达）：单消费者排空的活性不靠调用方各自补投，而由本件在退出点统一兑现——
/// 登记时先写「有唤醒请求」再读 drain 状态：drain 在跑则交由它的退出点必达补发；drain 不在跑则由登记方自己投递。
/// 退出点先清 drain 标志、再原子判定「仍有存量 ∧ 有唤醒请求」，两者同时成立时发且仅发一次唤醒。
/// 因此「执行期入队」的请求不会滞留，也不会因为重入守卫被静默吞掉（见 <see cref="ReentrantDrains"/>）。</para>
/// <para><b>构造契约</b>：本类型不保证无唤醒出口时的活性，因此 <c>wakeup</c> 是**必填**参数——「有队列但没有唤醒出口」
/// 在构造那一刻就抛 <see cref="ArgumentNullException"/>，不是靠注释声明、也不是靠计数器事后发现。
/// <see cref="KeyedQueueStats.StrandedWakeups"/> 只保留作「理论上不可达的出口缺失」证据（恒 0）。</para>
/// <para><b>同步算子清单</b>（无裸读裸写）：<c>_draining</c> 由 <c>Interlocked.Exchange</c> 置位、<c>Volatile.Read</c> 读取；
/// <c>_wakePending</c> 由 <c>Interlocked.Exchange</c> 置位与消费（读写本身就是屏障，因此「先写 flag 后读 draining」在两侧都成立）。</para>
/// </summary>
/// <typeparam name="TKey">键类型。</typeparam>
/// <typeparam name="TEntry">条目类型。</typeparam>
public sealed class VersionedKeyedQueue<TKey, TEntry>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, Item> _latest;

    /// <summary>唤醒出口（把「有工作待排空」投递到消费者的串行通道）。构造已强制非空；
    /// 声明为可空只为保留「理论不可达」的出口缺失分支（命中即计入 <see cref="KeyedQueueStats.StrandedWakeups"/>）。</summary>
    private readonly Action? _wakeup;

    private long _nextVersion;
    private int _draining;
    private int _wakePending;

    private long _enqueued;
    private long _consumed;
    private long _stale;
    private long _removed;
    private long _superseded;
    private long _drainRounds;
    private long _reentrantDrains;
    private long _residualWakeups;
    private long _strandedWakeups;

    /// <summary>「注册/合并」与「消费/移除」的互斥点：合并必须在键仍在队列内的瞬间完成，不能与消费交错。</summary>
    private readonly object _gate = new();

    private sealed record Item(long Version, TEntry Entry);

    /// <param name="keyComparer">键比较器（null = 默认）。</param>
    /// <param name="wakeup">唤醒出口（**必填**）：队列判定「有工作但当前无 drain 在跑」时调用一次（通常是「投递一次 drain」）。
    /// null 在构造处即抛 <see cref="ArgumentNullException"/>——没有出口就不存在活性保证，不允许被装配出来。</param>
    public VersionedKeyedQueue(IEqualityComparer<TKey>? keyComparer, Action wakeup)
    {
        ArgumentNullException.ThrowIfNull(wakeup);
        _latest = keyComparer == null
            ? new ConcurrentDictionary<TKey, Item>()
            : new ConcurrentDictionary<TKey, Item>(keyComparer);
        _wakeup = wakeup;
    }

    public int Count => _latest.Count;

    /// <summary>计数快照（可复算判据载体）。</summary>
    public KeyedQueueStats Stats => new(
        Interlocked.Read(ref _enqueued),
        Interlocked.Read(ref _consumed),
        Interlocked.Read(ref _stale),
        Interlocked.Read(ref _removed),
        Interlocked.Read(ref _superseded),
        Interlocked.Read(ref _drainRounds),
        Interlocked.Read(ref _reentrantDrains),
        Interlocked.Read(ref _residualWakeups),
        Interlocked.Read(ref _strandedWakeups));

    /// <summary>注册新版本（latest-wins），返回分配的单调版本号。</summary>
    public long Register(TKey key, TEntry entry)
    {
        long version;
        lock (_gate)
        {
            version = Interlocked.Increment(ref _nextVersion);
            if (_latest.TryGetValue(key, out _))
                Interlocked.Increment(ref _superseded);
            Interlocked.Increment(ref _enqueued);
            _latest[key] = new Item(version, entry);
        }

        SignalWork();
        return version;
    }

    /// <summary>
    /// 同键合并注册（原子）：键已存在时由 <paramref name="merge"/> 把 <paramref name="incoming"/> 并入现有条目，
    /// 并保留原版本号（同一逻辑待执行请求的强度提升/等待者追加，不制造过期版本）；键不存在时按
    /// <see cref="Register"/> 语义新建。返回 true = 已并入既有条目（<paramref name="live"/> 为合并结果）。
    /// <para>为什么必须原子：先 <see cref="TryGet"/> 再 <see cref="Register"/> 的两步式合并会与并发消费互相盖写——
    /// 既可能丢失更强的请求，也可能让调用方的结果契约（TCS）无人完成。</para>
    /// </summary>
    public bool TryMergeOrRegister(TKey key, TEntry incoming, Func<TEntry, TEntry, TEntry> merge, out TEntry live)
    {
        if (merge == null) throw new ArgumentNullException(nameof(merge));

        bool merged;
        lock (_gate)
        {
            if (_latest.TryGetValue(key, out var item))
            {
                live = merge(item.Entry, incoming);
                _latest[key] = item with { Entry = live };
                merged = true;
            }
            else
            {
                var version = Interlocked.Increment(ref _nextVersion);
                Interlocked.Increment(ref _enqueued);
                _latest[key] = new Item(version, incoming);
                live = incoming;
                merged = false;
            }
        }

        // 合并进来的请求同样需要唤醒：条目可能正停在「未消费」而当前无人排空。
        SignalWork();
        return merged;
    }

    /// <summary>当前全部条目快照（含各自版本号），供单消费者遍历。</summary>
    public IReadOnlyList<(TKey Key, TEntry Entry, long Version)> Snapshot()
    {
        var items = new List<(TKey, TEntry, long)>(_latest.Count);
        foreach (var kvp in _latest)
            items.Add((kvp.Key, kvp.Value.Entry, kvp.Value.Version));
        return items;
    }

    public bool TryGet(TKey key, out TEntry entry, out long version)
    {
        lock (_gate)
        {
            if (_latest.TryGetValue(key, out var item))
            {
                entry = item.Entry;
                version = item.Version;
                return true;
            }
        }

        entry = default!;
        version = 0;
        return false;
    }

    public bool TryRemove(TKey key)
    {
        lock (_gate)
        {
            if (!_latest.TryRemove(key, out _))
                return false;

            Interlocked.Increment(ref _removed);
            return true;
        }
    }

    /// <summary>
    /// 仅当 key 仍持有 <paramref name="snapshotVersion"/> 时才移除并返回其条目（true）；
    /// 否则（期间被更新为更新版本，或已被移除）返回 false——调用方据此丢弃过期条目。
    /// </summary>
    public bool TryConsumeIfLatest(TKey key, long snapshotVersion, out TEntry entry)
    {
        lock (_gate)
        {
            if (_latest.TryGetValue(key, out var item) && item.Version == snapshotVersion)
            {
                _latest.TryRemove(key, out _);
                Interlocked.Increment(ref _consumed);
                entry = item.Entry;
                return true;
            }
        }

        entry = default!;
        return false;
    }

    /// <summary>
    /// 单消费者排空（drain 骨架唯一实现）：对每个仍有最新条目的键仅执行最新版本（过期丢弃），执行后出队。
    /// <para><b>execute 的 false 是「本 pass 到此为止」，不是「剩余条目可以搁置」</b>：若 false 之后本快照仍有未遍历项，
    /// 视为调用方违约并抛 <see cref="InvalidOperationException"/>（固定前缀 <c>[VersionedKeyedQueue] execute=false</c>）。
    /// 队列不替调用方兜底重投——「暂时处理不了」的正确表达是返回 true 并自行重新登记（内核的帧顺延、
    /// 渲染队列的下一帧都是这么做的）；兜底重投会把「没处理完」变成惯性重试，掩盖调用方缺陷。</para>
    /// <para>false 只在「本快照恰好遍历完」时合法（等价于完成）；执行期新登记的项不在快照内，由退出点唤醒，不计违约。</para>
    /// <para>执行期重入不再静默返回：本次调用只登记唤醒请求，由正在跑的 drain 在退出点必达补发一次唤醒。</para>
    /// </summary>
    /// <param name="execute">最新版本条目执行委托 (key, entry, version) → 是否继续遍历（false=结束本 pass）。含结果契约（TCS）的消费方在此完成回调。</param>
    /// <param name="onStale">过期条目丢弃回调（期间被更新的旧版本；无结果契约场景可为 null）。</param>
    /// <param name="maxPasses">单次 drain 最大迭代轮数（预算护栏，防御 execute 反复注册造成的无限循环；默认无上限）。</param>
    public async Task DrainAllAsync(
        Func<TKey, TEntry, long, Task<bool>> execute,
        Action<TKey, TEntry>? onStale = null,
        int maxPasses = int.MaxValue)
    {
        if (execute == null) throw new ArgumentNullException(nameof(execute));
        if (maxPasses <= 0) maxPasses = 1;

        if (Interlocked.Exchange(ref _draining, 1) == 1)
        {
            // 执行期重入 = 「还有一份工作要排」：唤醒登记到外层 drain 的退出点，不静默丢弃。
            // 屏障：Interlocked.Exchange(_wakePending) 全屏障写。
            Interlocked.Exchange(ref _wakePending, 1);
            Interlocked.Increment(ref _reentrantDrains);
            return;
        }

        // 违约时禁止补发唤醒：否则「消费者拒绝处理 → 队列再叫一次 → 再拒绝」会变成无限重投。
        bool contractViolated = false;
        try
        {
            int pass = 0;
            while (_latest.Count > 0 && pass++ < maxPasses)
            {
                var snapshot = Snapshot();
                for (var index = 0; index < snapshot.Count; index++)
                {
                    var (key, entry, version) = snapshot[index];

                    // 版本去重：仅当仍是最新版本才执行（期间被更新则本次跳过，由新版本负责）
                    if (!TryConsumeIfLatest(key, version, out var current))
                    {
                        Interlocked.Increment(ref _stale);
                        onStale?.Invoke(key, entry);
                        continue;
                    }

                    if (!await execute(key, current, version).ConfigureAwait(true))
                    {
                        // false = 「本 pass 到此为止」。合法只有一种：本快照已无未遍历项（等价于完成）。
                        // 还有未遍历项 ⇒ 已有工作被留在队列里且没有任何一方会再叫醒它 = 违约（开发期直接炸）。
                        // 执行期新登记的项不在本快照内，由退出点补发唤醒，不构成违约。
                        var unvisited = snapshot.Count - (index + 1);
                        if (unvisited > 0)
                        {
                            contractViolated = true;
                            throw new InvalidOperationException(
                                $"[VersionedKeyedQueue] execute=false 时本 pass 仍有未遍历项（unvisited={unvisited}）："
                                + "false 只表示结束本 pass；「暂时处理不了」请返回 true 并自行重新登记");
                        }

                        break;
                    }
                }
            }
        }
        finally
        {
            // 顺序即协议：先开 drain 门，再判定唤醒请求——登记方「先写 wakePending 再读 _draining」，
            // 因此任何执行期登记要么被本次排空消费，要么被这里看见并补发唤醒。
            // 屏障：Interlocked.Exchange(_draining, 0) 全屏障写 ⇒ 其后的 Count/Exchange 不会上浮到开门之前。
            Interlocked.Exchange(ref _draining, 0);
            Interlocked.Increment(ref _drainRounds);
            if (!contractViolated)
                DeliverResidualWakeup();
        }
    }

    /// <summary>
    /// 退出点必达唤醒：仍有存量且存在执行期唤醒请求 ⇒ 发且仅发一次。
    /// <para>存量只可能来自「drain 期间的登记」（单 pass 遍历会消费掉快照内全部条目），因此这条路径即
    /// 「执行期入队不滞留」的兑现点；无唤醒出口时计入 <see cref="KeyedQueueStats.StrandedWakeups"/>，禁静默。</para>
    /// </summary>
    private void DeliverResidualWakeup()
    {
        // 屏障：Count 走 ConcurrentDictionary 内部锁（acquire），与登记侧「先插入条目后置 flag」构成发放顺序。
        if (_latest.Count == 0)
            return;

        // 屏障：Interlocked.Exchange(_wakePending, 0) 全屏障读改写；读到 1 即「drain 期间确有登记」。
        if (Interlocked.Exchange(ref _wakePending, 0) == 0)
            return;

        if (_wakeup is null)
        {
            Interlocked.Increment(ref _strandedWakeups);
            return;
        }

        Interlocked.Increment(ref _residualWakeups);
        _wakeup();
    }

    /// <summary>
    /// 登记工作并保证唤醒：写入唤醒请求必须早于读取 drain 状态（否则会落在「退出点已判定、尚未置位」的窗口里被漏掉）。
    /// </summary>
    private void SignalWork()
    {
        // 屏障：全屏障写先落地，随后的 Volatile.Read 不会被重排到它之前。
        Interlocked.Exchange(ref _wakePending, 1);

        // 屏障：Volatile.Read 只保证不重排与不缓存；判定本身的正确性依赖上面那次全屏障写。
        if (Volatile.Read(ref _draining) != 0)
            return; // 正在跑的 drain 的退出点负责必达补发

        if (_wakeup is null)
        {
            Interlocked.Increment(ref _strandedWakeups);
            return;
        }

        // 无 drain 在跑：由本次登记自己投递（多投的那一次只会做空排空）。
        // 屏障：全屏障写清 flag；此后到达的登记方读到 _draining==0 会自己投递，不会依赖本次清掉的 flag。
        Interlocked.Exchange(ref _wakePending, 0);
        _wakeup();
    }
}
