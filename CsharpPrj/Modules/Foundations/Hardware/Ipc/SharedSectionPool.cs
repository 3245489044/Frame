using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace Modules.Hardware.Ipc;

/// <summary>
/// 命名共享段：名字 + 映射 + 字节长度。
/// <para>占用位与最近使用时刻由 <see cref="SharedSectionPool{TKey}"/> 维护；一次性段的所有者只用 <see cref="DisposeMapping"/>。</para>
/// </summary>
public sealed class SharedSection
{
    /// <summary>段名（跨进程可按名打开）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>映射；一次性段被释放后为 null。</summary>
    public MemoryMappedFile? Mapping { get; set; }

    /// <summary>段字节长度（容量判据与字节账的计费单位）。</summary>
    public int Length { get; set; }

    /// <summary>是否被某一批次占用（占用中的段不可淘汰）。</summary>
    public bool InUse { get; set; }

    /// <summary>是否仍在池的字节账内（保证每个 <c>+Length</c> 恰有一个 <c>−Length</c>）。</summary>
    internal bool Counted { get; set; }

    /// <summary>最近一次取用/归还的毫秒时刻（LRU 序键）。</summary>
    public long LastUseMs { get; set; }

    /// <summary>
    /// 段所属形状（单段字节数；<c>0</c> = 不参与形状登记，历史行为）。
    /// <para>池只保留「当前已登记形状」的段；形状退出登记集合时，这些段在归还/下次取用时被释放。</para>
    /// </summary>
    public long ShapeBytes { get; set; }

    /// <summary>释放映射但不归还池（只给一次性段的所有者用）。</summary>
    public void DisposeMapping()
    {
        Mapping?.Dispose();
        Mapping = null;
    }
}

/// <summary>形状登记来源（低频账里按集合报，不硬塞成单个字符串）。</summary>
[Flags]
public enum SectionRegistrationSource
{
    None = 0,
    Batch = 1,
    SingleCard = 2,
}

/// <summary>一次登记引起的形状集合/预算变化（供调用方在变化时记一条账）。</summary>
public readonly struct ShapeBudgetChange
{
    public ShapeBudgetChange(bool changed, int generation, long demandBytes, long budgetBytes,
        long evictedBytes, long evictedEntries)
    {
        Changed = changed;
        Generation = generation;
        DemandBytes = demandBytes;
        BudgetBytes = budgetBytes;
        EvictedBytes = evictedBytes;
        EvictedEntries = evictedEntries;
    }

    /// <summary>形状集合是否变化（新增/退出）；仅卡数变化不算。</summary>
    public bool Changed { get; }
    public int Generation { get; }
    public long DemandBytes { get; }
    public long BudgetBytes { get; }
    public long EvictedBytes { get; }
    public long EvictedEntries { get; }
}

/// <summary>
/// 命名共享段的通用池：占用互斥 + LRU 淘汰 + 条数容量 + 常驻字节账。
/// <para>两种用法共用一套账：租用（<see cref="TryRent"/> / <see cref="TryCreateLeased"/> / <see cref="Return"/>）
/// 与缓存（<see cref="TryGet"/> / <see cref="CreateDetached"/> / <see cref="TryAdmit"/>）。</para>
/// <para><b>字节账是增量账</b>：只在池内两处写入——建段时 <c>+Length</c>，销毁/转一次性时 <c>-Length</c>。
/// 因此账里包含「已租出但未归还」的段：它们同样占着映射且不可淘汰，必须计入容量判据。</para>
/// <para>每个池实例各持一把锁；不同池之间不共享锁，避免跨池争用。</para>
/// </summary>
/// <typeparam name="TKey">段键（items 段=条目数、输出帧=尺寸+槽位、体积带=条数、背景=版本+裁片键）。</typeparam>
public sealed class SharedSectionPool<TKey>
    where TKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, SharedSection> _sections = new();
    private readonly Func<string> _newName;
    private readonly int _capacity;
    /// <summary>常驻字节上界；<c>null</c> = 不按字节限制，<c>0</c> = 零预算（任何段都建不出来）。</summary>
    private long? _byteBudget;
    private long _residentBytes;
    private long _created;
    private long _reused;

    /// <summary>形状登记项：同一形状取 max(卡数)，不求和（被拒的单卡本来就包含在批内卡数里）。</summary>
    private sealed class ShapeRegistration
    {
        public int MaxCards;
        public long LastSeenMs;
        public SectionRegistrationSource Sources;
    }

    private readonly Dictionary<long, ShapeRegistration> _shapes = new();
    private readonly List<long> _staleShapes = new();
    private readonly List<TKey> _staleKeys = new();
    private readonly long _shapeIdleMs;
    private int _generation;



    /// <param name="newName">段名工厂（前缀 + 进程 + 序号由调用方决定，保证与本进程一次性段不撞名）。</param>
    /// <param name="capacity">常驻条数上界。</param>
    /// <param name="byteBudget">常驻字节上界；<c>null</c> = 不按字节限制，<c>0</c> = 零预算。</param>
    /// <param name="shapeIdleMs">
    /// 形状多久没被登记即视为退出集合（≤0 = 不按时间回收）。默认 1000ms 的依据：
    /// ① 覆盖一次 resize 的抖动窗口（拖动改尺寸会连续若干帧在多个形状间跳，1s≈60 帧远大于任何单帧交付延迟 1–2 拍）；
    /// ② 有界：一次短暂的 4K 会话不会把 474.6 MiB 永久钉在池里；
    /// ③ 不能更短：小于「旧的最后一批在途请求 + 下一批登记」的间隔会在同一帧内误淘汰刚建好的段。
    /// </param>
    public SharedSectionPool(Func<string> newName, int capacity, long? byteBudget = null, long shapeIdleMs = 1000)
    {
        _newName = newName ?? throw new ArgumentNullException(nameof(newName));
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity), "段池容量必须为正");
        if (byteBudget is < 0) throw new ArgumentOutOfRangeException(nameof(byteBudget), "字节预算不能为负");
        _capacity = capacity;
        _byteBudget = byteBudget;
        _shapeIdleMs = shapeIdleMs;
    }

    /// <summary>当前池内条数（已归还的常驻段；租出未归还的段不在表中，但计入 <see cref="ResidentBytes"/>）。</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _sections.Count;
        }
    }

    /// <summary>
    /// 常驻字节上界（**派生只读**）：由形状登记推出 <c>min(Σ shapeBytes×maxCards, 硬顶)</c>，
    /// <c>null</c> = 未按形状登记过；<c>0</c> = 零预算。
    /// <para>没有 setter：预算只有一个写者（<see cref="RegisterShape"/>），值由当前登记集合推出，
    /// 与调用顺序无关（max / min / sum 均满足交换律与幂等）。</para>
    /// </summary>
    public long? ByteBudget
    {
        get { lock (_gate) return _byteBudget; }
    }

    /// <summary>预算派生所依据的「形状需求」字节数（Σ 形状字节 × 该形状最大卡数）。</summary>
    public long DemandBytes
    {
        get { lock (_gate) return DemandLocked(); }
    }

    /// <summary>形状集合代数：只在形状新增/退出时递增，卡数变化不变。</summary>
    public int Generation
    {
        get { lock (_gate) return _generation; }
    }

    /// <summary>
    /// 登记本拍用到的段形状（单段字节 + 卡数）。两条路径（批量 / 单卡）都只调这里，不直接写预算。
    /// <para>同一形状多次登记取 <c>max(cards)</c>：被拒的单卡本来就包含在批内卡数里，求和会双算。</para>
    /// <para>形状退出集合（超过 <c>shapeIdleMs</c> 未被登记）时递增代数并淘汰其段；同形状卡数变化不淘汰。</para>
    /// </summary>
    public ShapeBudgetChange RegisterShape(
        long shapeBytes, int cards, long hardCeilingBytes,
        SectionRegistrationSource source, long nowMs)
    {
        if (shapeBytes <= 0) throw new ArgumentOutOfRangeException(nameof(shapeBytes), "形状字节必须为正");
        lock (_gate)
        {
            var shapeSetChanged = false;

            if (_shapeIdleMs > 0)
            {
                _staleShapes.Clear();
                foreach (var pair in _shapes)
                {
                    if (nowMs - pair.Value.LastSeenMs > _shapeIdleMs) _staleShapes.Add(pair.Key);
                }

                foreach (var stale in _staleShapes)
                {
                    _shapes.Remove(stale);
                    shapeSetChanged = true;
                }
            }

            if (_shapes.TryGetValue(shapeBytes, out var registration))
            {
                if (cards > registration.MaxCards) registration.MaxCards = cards;
                registration.LastSeenMs = nowMs;
                registration.Sources |= source;
            }
            else
            {
                _shapes[shapeBytes] = new ShapeRegistration
                {
                    MaxCards = Math.Max(1, cards),
                    LastSeenMs = nowMs,
                    Sources = source,
                };
                shapeSetChanged = true;
            }

            long evictedBytes = 0;
            long evictedEntries = 0;
            if (shapeSetChanged)
            {
                _generation++;
                EvictUnregisteredShapesLocked(ref evictedBytes, ref evictedEntries);
            }

            var demand = DemandLocked();
            _byteBudget = Math.Min(Math.Max(1, demand), Math.Max(1, hardCeilingBytes));
            return new ShapeBudgetChange(
                shapeSetChanged, _generation, demand, _byteBudget.Value, evictedBytes, evictedEntries);
        }
    }

    /// <summary>形状快照（只在变化时记账用，允许分配）。</summary>
    public List<(long ShapeBytes, int Cards, SectionRegistrationSource Sources)> ShapeSnapshot()
    {
        lock (_gate)
        {
            var list = new List<(long, int, SectionRegistrationSource)>(_shapes.Count);
            foreach (var pair in _shapes)
            {
                list.Add((pair.Key, pair.Value.MaxCards, pair.Value.Sources));
            }

            return list;
        }
    }

    private long DemandLocked()
    {
        var demand = 0L;
        foreach (var pair in _shapes) demand += pair.Key * pair.Value.MaxCards;
        return demand;
    }

    /// <summary>淘汰「形状不在登记集合内」的段；占用中的留给 <see cref="Return"/> 时释放。</summary>
    private void EvictUnregisteredShapesLocked(ref long evictedBytes, ref long evictedEntries)
    {
        _staleKeys.Clear();
        foreach (var pair in _sections)
        {
            var section = pair.Value;
            if (section.InUse || section.ShapeBytes == 0) continue;
            if (!_shapes.ContainsKey(section.ShapeBytes)) _staleKeys.Add(pair.Key);
        }

        foreach (var key in _staleKeys)
        {
            var evicted = TryEvictLocked(key);
            if (evicted is null) continue;
            evictedBytes += evicted.Length;
            evictedEntries++;
        }
    }

    /// <summary>常驻字节总量（含占用中的段）。</summary>
    public long ResidentBytes
    {
        get
        {
            lock (_gate) return _residentBytes;
        }
    }

    /// <summary>累计新建段数（含转为一次性与已淘汰的段）。</summary>
    public long Created => Interlocked.Read(ref _created);

    /// <summary>累计命中复用次数（租用命中 + 缓存命中）。</summary>
    public long Reused => Interlocked.Read(ref _reused);

    /// <summary>租用命中：常驻、未被占用、映射可用 ⇒ 标记占用并刷新 LRU。</summary>
    public bool TryRent(TKey key, out SharedSection? section)
    {
        lock (_gate)
        {
            if (_sections.TryGetValue(key, out var pooled) && !pooled.InUse && pooled.Mapping is not null)
            {
                // 形状退出登记集合后不再出租：当场释放，按未命中处理（调用方会按新形状新建）。
                if (pooled.ShapeBytes != 0 && !_shapes.ContainsKey(pooled.ShapeBytes))
                {
                    // 统一走 TryEvictLocked：它保证只释放 InUse == false 的段（此处 pooled.InUse 已为 false）。
                    TryEvictLocked(key);
                    section = null;
                    return false;
                }

                pooled.InUse = true;
                pooled.LastUseMs = Environment.TickCount64;
                Interlocked.Increment(ref _reused);
                section = pooled;
                return true;
            }
        }

        section = null;
        return false;
    }

    /// <summary>
    /// 租用未命中时新建：先按字节预算淘汰空闲段，仍放不下 ⇒ <c>null</c>（调用方退回一次性段）。
    /// <para>返回的段已标记占用并计入常驻字节，调用方必须走 <see cref="Return"/>。</para>
    /// </summary>
    public SharedSection? TryCreateLeased(int length, out string failure) => TryCreateLeased(length, 0, out failure);

    /// <summary>同上，并给新段打上形状（<paramref name="shapeBytes"/> = 0 表示不参与形状登记）。</summary>
    public SharedSection? TryCreateLeased(int length, long shapeBytes, out string failure)
    {
        lock (_gate)
        {
            if (_byteBudget is { } byteBudget)
            {
                while (_residentBytes + length > byteBudget && TryEvictLocked())
                {
                }

                if (_residentBytes + length > byteBudget)
                {
                    failure = string.Empty;
                    return null;
                }
            }

            var section = CreateLocked(length, out failure);
            if (section is null) return null;
            section.InUse = true;
            section.ShapeBytes = shapeBytes;
            _residentBytes += section.Length;
            Interlocked.Increment(ref _created);
            return section;
        }
    }

    /// <summary>归还租用段：同键已有他段 ⇒ 本段转一次性；条数超限且腾不出槽位 ⇒ 释放。</summary>
    public void Return(TKey key, SharedSection section)
    {
        lock (_gate)
        {
            // 重复归还：已被池释放/转一次性（账已扣），幂等忽略，不再第二次扣账。
            if (!section.Counted) return;

            section.InUse = false;
            section.LastUseMs = Environment.TickCount64;

            if (_sections.TryGetValue(key, out var existing) && !ReferenceEquals(existing, section))
            {
                DisposeIfIdleLocked(section);
                return;
            }

            if (!_sections.ContainsKey(key) && _sections.Count >= _capacity && !TryEvictLocked())
            {
                DisposeIfIdleLocked(section);
                return;
            }

            // 形状已退出登记集合：不回收进池，统一按「空闲才释放」处理
            // （否则换形状后旧段会长期常驻；占用中的段由持有者归还时再走这里）。
            if (section.ShapeBytes != 0 && !_shapes.ContainsKey(section.ShapeBytes))
            {
                DisposeIfIdleLocked(section);
                return;
            }

            _sections[key] = section;
        }
    }

    /// <summary>缓存命中：常驻、未被占用、映射可用 ⇒ 刷新 LRU。</summary>
    public bool TryGet(TKey key, out SharedSection? section)
    {
        lock (_gate)
        {
            if (_sections.TryGetValue(key, out var cached) && !cached.InUse && cached.Mapping is not null)
            {
                cached.LastUseMs = Environment.TickCount64;
                Interlocked.Increment(ref _reused);
                section = cached;
                return true;
            }
        }

        section = null;
        return false;
    }

    /// <summary>
    /// 缓存用法的新建：建段即计入常驻字节，**不**做容量淘汰（由 <see cref="TryAdmit"/> 决定去留）。
    /// <para>建好但写失败时调用 <see cref="Abandon"/> 把账扣回，映射由调用方释放。</para>
    /// </summary>
    public SharedSection? CreateDetached(int length, out string failure)
    {
        lock (_gate)
        {
            var section = CreateLocked(length, out failure);
            if (section is null) return null;
            _residentBytes += section.Length;
            Interlocked.Increment(ref _created);
            return section;
        }
    }

    /// <summary>
    /// 收编已建的缓存段：按条数/字节淘汰到装得下再入池。
    /// <para>返回 <c>false</c> ⇒ 放不下，池已把该段从字节账扣除并放弃所有权，调用方按一次性段处理。</para>
    /// </summary>
    public bool TryAdmit(TKey key, SharedSection section)
    {
        lock (_gate)
        {
            while (_sections.Count >= _capacity || OverBudgetLocked())
            {
                if (!TryEvictLocked()) break;
            }

            if (_sections.Count >= _capacity || OverBudgetLocked())
            {
                UncountLocked(section);
                return false;
            }

            if (_sections.Remove(key, out var stale)) DisposeLocked(stale);
            section.InUse = false;
            section.LastUseMs = Environment.TickCount64;
            _sections[key] = section;
            return true;
        }
    }

    /// <summary>放弃一个已计入常驻字节的段（写失败路径）：只扣账，不释放映射。</summary>
    public void Abandon(SharedSection section)
    {
        lock (_gate) UncountLocked(section);
    }

    /// <summary>键集合查询（背景段据此区分「版本变了」与「只是裁片键不同」）。</summary>
    public bool AnyKey(Predicate<TKey> predicate)
    {
        lock (_gate)
        {
            foreach (var key in _sections.Keys)
            {
                if (predicate(key)) return true;
            }
        }

        return false;
    }

    private bool OverBudgetLocked() => _byteBudget is { } byteBudget && _residentBytes > byteBudget;

    private SharedSection? CreateLocked(int length, out string failure)
    {
        failure = string.Empty;
        try
        {
            var name = _newName();
            return new SharedSection
            {
                Name = name,
                Mapping = MemoryMappedFile.CreateNew(name, length),
                Length = length,
                Counted = true,
                LastUseMs = Environment.TickCount64,
            };
        }
        catch (Exception ex)
        {
            // 不吞错误：段创建失败要把类型与 Win32 码带出去，供调用方分类（不许退化成一句不可写）。
            failure = ex.GetType().Name + ":hr=0x"
                      + ex.HResult.ToString("X8", CultureInfo.InvariantCulture)
                      + ":win32=0x" + Marshal.GetLastWin32Error().ToString("X8", CultureInfo.InvariantCulture)
                      + ":" + ex.Message;
            return null;
        }
    }

    /// <summary>淘汰最久未用的空闲段；全部占用中 ⇒ false。</summary>
    private bool TryEvictLocked()
    {
        var oldestKey = default(TKey);
        var oldestUse = long.MaxValue;
        var found = false;
        foreach (var pair in _sections)
        {
            if (pair.Value.InUse || pair.Value.LastUseMs >= oldestUse) continue;
            oldestUse = pair.Value.LastUseMs;
            oldestKey = pair.Key;
            found = true;
        }

        return found && TryEvictLocked(oldestKey) is not null;
    }

    /// <summary>
    /// **唯一淘汰入口**：表内条目、<c>InUse == false</c> 才可释放；占用中的一律不动（防 use-after-free）。
    /// <para>调用方必须已持有 <c>_gate</c>：占用位与淘汰判定在同一把锁里完成。
    /// 淘汰成功返回被释放的段（供调用方记字节/条数），否则 <c>null</c>。</para>
    /// </summary>
    private SharedSection? TryEvictLocked(TKey key)
    {
        if (!_sections.TryGetValue(key, out var section) || section.InUse) return null;
        if (!_sections.Remove(key)) return null;
        DisposeLocked(section);
        return section;
    }

    /// <summary>表外归还段（尚不在 <c>_sections</c>）的统一释放：同样只认 <c>InUse == false</c>。</summary>
    private void DisposeIfIdleLocked(SharedSection section)
    {
        if (section.InUse) return;
        DisposeLocked(section);
    }

    private void DisposeLocked(SharedSection section)
    {
        section.Mapping?.Dispose();
        section.Mapping = null;
        UncountLocked(section);
    }

    /// <summary>把段移出字节账（幂等）：每个 <c>+Length</c> 只对应一次扣账。</summary>
    private void UncountLocked(SharedSection section)
    {
        if (!section.Counted) return;
        section.Counted = false;
        _residentBytes -= section.Length;
    }
}
