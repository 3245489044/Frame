using System;
using System.Collections.Generic;

namespace Modules.Hardware.Graphics;

/// <summary>单调计数器的一次读数（具名 + 长整值）。</summary>
public readonly record struct CounterReading(string Name, long Value);

/// <summary>
/// 某 <b>一代载体实例</b>的计数快照（不可变）：代标识 + 具名读数。
/// <para><b>代由持有者分配</b>：同一实例恒定，换实例必须换值。本类型不自造代——是否换代只有持有者知道，
/// 框架猜出来的「代」会把「同一实例的计数回退」和「换了一个新实例」混成一件事。</para>
/// <para>读数缺名按 0 读（计数器域从 0 起，未出现 ≠ 未知）；空名 / 重名在构造期抛：
/// 同一代同名两个值就是两个写者，静默取其一等于让判据不可复算。</para>
/// </summary>
public sealed class CounterSnapshot
{
    /// <summary>空快照（代 0、无读数）。</summary>
    public static readonly CounterSnapshot Empty = new(0, Array.Empty<CounterReading>());

    private readonly Dictionary<string, long> _values;

    /// <param name="generation">载体实例代（同实例恒定；换实例必须换值）。</param>
    /// <param name="readings">具名读数（可空 ⇒ 无读数）。</param>
    public CounterSnapshot(long generation, IEnumerable<CounterReading>? readings)
    {
        Generation = generation;
        _values = new Dictionary<string, long>(StringComparer.Ordinal);
        if (readings is null) return;

        foreach (var reading in readings)
        {
            if (string.IsNullOrWhiteSpace(reading.Name))
                throw new ArgumentException("计数器名不能为空（空名 = 未声明）", nameof(readings));

            if (!_values.TryAdd(reading.Name, reading.Value))
                throw new ArgumentException($"计数器名重复：{reading.Name}", nameof(readings));
        }
    }

    /// <summary>载体实例代。</summary>
    public long Generation { get; }

    /// <summary>读数条目数。</summary>
    public int Count => _values.Count;

    /// <summary>一次性读数投影（只读；缺名 ⇒ 0）。</summary>
    public IReadOnlyDictionary<string, long> Values => _values;

    /// <summary>某计数器的读数（未出现 ⇒ 0）。</summary>
    /// <param name="name">计数器名。</param>
    public long Value(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _values.TryGetValue(name, out var value) ? value : 0L;
    }
}

/// <summary>
/// 实例计数器累计器：把「某个载体实例的单调计数」跨观测、跨实例换代累加成会话总量。
/// <para><b>要解决的事实</b>：计数器属于实例，会话属于宿主。实例被替换（设备重建、presenter 换代）后，
/// 旧实例的增量只到替换那一刻为止，新实例的计数从 0 重新开始——两者都不等于「本会话一共发生了多少次」。
/// 直接用「当前实例计数」当会话总量会丢掉前半段；直接相加两代实例的计数又会把「新实例启动前的历史」算进来。</para>
/// <para><b>三条不变量（可复算）</b>：</para>
/// <para>1. <see cref="Totals"/> 只增：同一代内计数回退按 0 计（单调契约违反不回滚已累计，也不写成负数）。</para>
/// <para>2. 换代必须有终值才能结清：<see cref="ObserveAcross"/> 先并入旧代自上次观测以来的增量，再把新代读数整段并入
/// （新实例从 0 起，故其整段读数都属于本会话）。</para>
/// <para>3. 换代缺终值 ⇒ 旧代增量视为不可观测：<see cref="Observe"/> 遇代变化只重定基、<b>不猜测</b>、不计入。</para>
/// <para><b>并发</b>：本类型不加锁（不把锁策略内建进机制）；同一累计器的观测必须由持有者串行。</para>
/// </summary>
public sealed class CounterAccumulator
{
    /// <summary>尚未对齐基线的代哨兵值。</summary>
    public const long NoGeneration = -1L;

    private readonly Dictionary<string, long> _last = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _total = new(StringComparer.Ordinal);

    /// <summary>最近一次观测的代（未对齐 ⇒ <see cref="NoGeneration"/>）。</summary>
    public long Generation { get; private set; } = NoGeneration;

    /// <summary>是否已对齐基线。</summary>
    public bool HasBaseline => Generation != NoGeneration;

    /// <summary>某计数器的累计增量（从未出现 ⇒ 0）。</summary>
    /// <param name="name">计数器名。</param>
    public long Total(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _total.TryGetValue(name, out var value) ? value : 0L;
    }

    /// <summary>累计增量投影（只读快照；读取频率低，故每次复制，避免把可变字典交出去）。</summary>
    public IReadOnlyDictionary<string, long> Totals => new Dictionary<string, long>(_total, StringComparer.Ordinal);

    /// <summary>
    /// 对齐基线：记下当前读数但<b>不计入</b>累计（接管一个已有历史的实例时唯一正确入口）。
    /// </summary>
    /// <param name="snapshot">当前读数。</param>
    public void Baseline(CounterSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        _last.Clear();
        foreach (var pair in snapshot.Values) _last[pair.Key] = pair.Value;
        Generation = snapshot.Generation;
    }

    /// <summary>
    /// 观测一次：同代并入「本次读数 − 上次读数」；换代为不可结清的重定基（见类型注释不变量 3）。
    /// <para>首次观测等价 <see cref="Baseline"/>（不把实例启动前的历史算进累计）。</para>
    /// </summary>
    /// <param name="snapshot">当前读数。</param>
    public void Observe(CounterSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!HasBaseline || snapshot.Generation != Generation)
        {
            Baseline(snapshot);
            return;
        }

        AddDelta(snapshot);
    }

    /// <summary>
    /// 换代观测：先按旧实例终值结清旧代增量，再把新实例读数整段并入（新实例计数从 0 起）。
    /// <para><paramref name="priorFinal"/> 的代与当前代不一致时跳过结清：旧代早已重定基，再结清会重复计入。</para>
    /// </summary>
    /// <param name="priorFinal">旧实例被替换前的最终读数。</param>
    /// <param name="next">新实例的首次读数。</param>
    public void ObserveAcross(CounterSnapshot priorFinal, CounterSnapshot next)
    {
        ArgumentNullException.ThrowIfNull(priorFinal);
        ArgumentNullException.ThrowIfNull(next);

        if (HasBaseline && priorFinal.Generation == Generation) AddDelta(priorFinal);

        Baseline(next);
        AddWhole(next);
    }

    /// <summary>清空基线与累计（重新接管另一个会话时用）。</summary>
    public void Reset()
    {
        _last.Clear();
        _total.Clear();
        Generation = NoGeneration;
    }

    /// <summary>并入「本次读数 − 上次读数」；未出现过的名字以 0 为上次读数（该计数自实例创建起累加）。</summary>
    private void AddDelta(CounterSnapshot snapshot)
    {
        foreach (var pair in snapshot.Values)
        {
            var last = _last.TryGetValue(pair.Key, out var seen) ? seen : 0L;
            Accumulate(pair.Key, pair.Value - last);
            _last[pair.Key] = pair.Value;
        }
    }

    /// <summary>并入整段读数（新实例从 0 起，其全部计数都属于本会话）。</summary>
    private void AddWhole(CounterSnapshot snapshot)
    {
        foreach (var pair in snapshot.Values) Accumulate(pair.Key, pair.Value);
    }

    /// <summary>并入增量；非正增量不改变累计（计数回退是单调契约违反，不回滚、不写成负）。</summary>
    private void Accumulate(string name, long delta)
    {
        if (delta <= 0L) return;
        _total[name] = Total(name) + delta;
    }
}
