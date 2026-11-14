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

    /// <summary>释放映射但不归还池（只给一次性段的所有者用）。</summary>
    public void DisposeMapping()
    {
        Mapping?.Dispose();
        Mapping = null;
    }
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

    /// <param name="newName">段名工厂（前缀 + 进程 + 序号由调用方决定，保证与本进程一次性段不撞名）。</param>
    /// <param name="capacity">常驻条数上界。</param>
    /// <param name="byteBudget">常驻字节上界；<c>null</c> = 不按字节限制，<c>0</c> = 零预算。</param>
    public SharedSectionPool(Func<string> newName, int capacity, long? byteBudget = null)
    {
        _newName = newName ?? throw new ArgumentNullException(nameof(newName));
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity), "段池容量必须为正");
        if (byteBudget is < 0) throw new ArgumentOutOfRangeException(nameof(byteBudget), "字节预算不能为负");
        _capacity = capacity;
        _byteBudget = byteBudget;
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
    /// 常驻字节上界：<c>null</c> = 不按字节限制，<c>0</c> = 零预算。
    /// <para>0 与 null 是两件事（0 不是「不限」）：调用方按 min(形状需求, 硬顶) 设置具体值；
    /// 形状需求本身不能当上限，否则判据永远不触发。</para>
    /// </summary>
    public long? ByteBudget
    {
        get { lock (_gate) return _byteBudget; }
        set { lock (_gate) _byteBudget = value is < 0 ? 0 : value; }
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
    public SharedSection? TryCreateLeased(int length, out string failure)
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
                DisposeLocked(section);
                return;
            }

            if (!_sections.ContainsKey(key) && _sections.Count >= _capacity && !TryEvictLocked())
            {
                DisposeLocked(section);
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

        if (!found || !_sections.Remove(oldestKey, out var evicted)) return false;
        DisposeLocked(evicted);
        return true;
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
