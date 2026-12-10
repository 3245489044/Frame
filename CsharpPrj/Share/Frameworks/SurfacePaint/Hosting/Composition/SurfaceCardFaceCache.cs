#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 卡面缓存（**四元组键**：卡键 + 期望面尺寸 + 光签名 + 合成模式）：引擎这一拍没给面时，
/// 复用该卡上一张同键好帧，而不是立刻改打 CPU。
/// <para>为什么必须有键而不是「按卡键缓存」：卡键不变但尺寸/光/合成模式任一变化时像素就会变，
/// 少一个字段就串味（按钮贴上别的尺寸的面、或旧光照的面）。键构造点唯一（<see cref="KeyOf"/>），
/// 缺一即抛，禁默认值补位。</para>
/// <para>所有权（与 <see cref="SurfaceFrameStore"/> 的约定）：主本是本类持有的克隆，帧库**不**释放它；
/// <see cref="TryRent"/> 每次返回一份新的克隆，消费侧必须按 <c>Owned = true</c> 交给帧库释放，
/// 否则要么每帧泄漏、要么主本被帧库 Dispose（use-after-dispose）。</para>
/// <para>本类**不判断**何时可复用：分层帧的面含前序卡裁片，调用方必须在分层帧给出 null 键。</para>
/// </summary>
public sealed class SurfaceCardFaceCache
{
    /// <summary>缓存键（六元组；字段缺一 ⇒ 构造时抛，禁默认值）。</summary>
    /// <param name="CardKey">稳定卡键。</param>
    /// <param name="WidthPx">期望面宽（像素）。</param>
    /// <param name="HeightPx">期望面高（像素）。</param>
    /// <param name="OriginXPx">卡在窗体客户区内的像素 X（背板取样原点：位移必须换面，否则粘旧背景）。</param>
    /// <param name="OriginYPx">卡在窗体客户区内的像素 Y。</param>
    /// <param name="LightToken">光签名（必须与面指纹同一枚令牌：指针命中卡用动态令牌）。</param>
    /// <param name="CompositionMode">合成模式令牌（含背景代次；模式变了像素口径就变）。</param>
    public readonly record struct Key(
        string CardKey, int WidthPx, int HeightPx, int OriginXPx, int OriginYPx,
        string LightToken, string CompositionMode);

    private sealed class Entry
    {
        internal Entry(Bitmap master, long lastUsed)
        {
            Master = master;
            LastUsed = lastUsed;
        }

        internal Bitmap Master { get; }
        internal long LastUsed { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<Key, Entry> _entries = new();
    private readonly int _capacity;
    private long _clock;
    private long _stored;
    private long _reuses;
    private long _misses;
    private long _evictions;
    private long _cloneFailures;

    /// <summary>建缓存。</summary>
    /// <param name="capacity">按**卡数**计的上限（默认 96；超出淘汰最久未用的一张并 Dispose）。</param>
    public SurfaceCardFaceCache(int capacity = 96) => _capacity = Math.Max(1, capacity);

    /// <summary>已存入的卡面数（实例累计）。</summary>
    public long Stored => Interlocked.Read(ref _stored);

    /// <summary>复用命中次数（稳态帧的可见判据：&gt;0 表示未再走 CPU 回退）。</summary>
    public long Reuses => Interlocked.Read(ref _reuses);

    /// <summary>未命中次数（首帧/键变化/已被淘汰）。</summary>
    public long Misses => Interlocked.Read(ref _misses);

    /// <summary>淘汰次数。</summary>
    public long Evictions => Interlocked.Read(ref _evictions);

    /// <summary>主本克隆失败次数（设备丢失/主本被外部释放；不得与普通未命中混同）。</summary>
    public long CloneFailures => Interlocked.Read(ref _cloneFailures);

    /// <summary>当前缓存条目数。</summary>
    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>
    /// 构造六元组键（**唯一构造点**）：任一项缺失/非法 ⇒ 抛（禁用默认值把缺失静默成一个合法键）。
    /// </summary>
    /// <param name="cardKey">稳定卡键。</param>
    /// <param name="widthPx">期望面宽（像素，&gt;0）。</param>
    /// <param name="heightPx">期望面高（像素，&gt;0）。</param>
    /// <param name="originXPx">卡在窗体客户区内的像素 X（背板取样原点）。</param>
    /// <param name="originYPx">卡在窗体客户区内的像素 Y。</param>
    /// <param name="lightToken">光签名（非空）。</param>
    /// <param name="compositionMode">合成模式令牌（非空）。</param>
    public static Key KeyOf(
        string? cardKey, int widthPx, int heightPx, int originXPx, int originYPx,
        string? lightToken, string? compositionMode)
    {
        if (string.IsNullOrWhiteSpace(cardKey))
        {
            throw new ArgumentException("卡键不得为空：缺键的缓存必然串味", nameof(cardKey));
        }

        if (widthPx <= 0 || heightPx <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(widthPx), "期望面尺寸必须为正像素：" + widthPx + "x" + heightPx);
        }

        if (string.IsNullOrWhiteSpace(lightToken))
        {
            throw new ArgumentException("光签名不得为空：无光令牌时不得复用（会粘旧光照）", nameof(lightToken));
        }

        if (string.IsNullOrWhiteSpace(compositionMode))
        {
            throw new ArgumentException("合成模式不得为空：模式决定像素口径", nameof(compositionMode));
        }

        return new Key(cardKey!, widthPx, heightPx, originXPx, originYPx, lightToken!, compositionMode!);
    }

    /// <summary>
    /// 取一份可消费的克隆（命中 ⇒ true）。消费侧必须按 <c>Owned = true</c> 交帧库释放。
    /// </summary>
    /// <param name="key">四元组键。</param>
    /// <param name="clone">命中时的克隆位图（调用方持有）。</param>
    public bool TryRent(in Key key, out Bitmap? clone)
    {
        clone = null;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                Interlocked.Increment(ref _misses);
                return false;
            }

            entry.LastUsed = ++_clock;
            try
            {
                clone = (Bitmap)entry.Master.Clone();
            }
            catch (Exception)
            {
                // 主本已不可克隆（被外部释放/设备丢失）：按未命中处理，下一次 Store 会覆盖。
                // 计数与普通 miss 分开，避免「缓存复用率」把设备丢失读成正常未命中。
                Interlocked.Increment(ref _cloneFailures);
                return false;
            }
        }

        Interlocked.Increment(ref _reuses);
        return true;
    }

    /// <summary>
    /// 存入一张**引擎成功**的卡面（内部存克隆：引擎位图的生命周期归帧泵，不得跨帧引用）。
    /// </summary>
    /// <param name="key">四元组键。</param>
    /// <param name="face">引擎产出的卡面。</param>
    public void Store(in Key key, Bitmap face)
    {
        ArgumentNullException.ThrowIfNull(face);
        lock (_gate)
        {
            // 克隆必须在锁内：锁外克隆与 TryRent 的克隆/使用会并发触碰同一 GDI+ 位图，
            // 实测抛 "Object is currently in use elsewhere"（surface.refresh.failed.card）。
            Bitmap master;
            try
            {
                master = (Bitmap)face.Clone();
            }
            catch (Exception)
            {
                // 引擎位图已不可克隆（设备丢失/已被释放）：按「本次未入缓存」显式记账，不吞成静默成功。
                Interlocked.Increment(ref _cloneFailures);
                return;
            }

            if (_entries.TryGetValue(key, out var existing))
            {
                existing.Master.Dispose();
                _entries.Remove(key);
            }

            _entries[key] = new Entry(master, ++_clock);
            while (_entries.Count > _capacity)
            {
                var oldestKey = default(Key);
                var oldestUsed = long.MaxValue;
                var found = false;
                foreach (var pair in _entries)
                {
                    if (pair.Value.LastUsed >= oldestUsed) continue;
                    oldestUsed = pair.Value.LastUsed;
                    oldestKey = pair.Key;
                    found = true;
                }

                if (!found) break;
                _entries[oldestKey].Master.Dispose();
                _entries.Remove(oldestKey);
                Interlocked.Increment(ref _evictions);
            }
        }

        Interlocked.Increment(ref _stored);
    }

    /// <summary>清空（卸载/测试）：主本一并 Dispose。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            foreach (var entry in _entries.Values) entry.Master.Dispose();
            _entries.Clear();
        }
    }
}
