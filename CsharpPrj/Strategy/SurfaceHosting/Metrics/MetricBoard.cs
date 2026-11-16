#nullable enable

using System;
using System.Collections.Generic;

namespace Strategy.SurfaceHosting.Metrics;

/// <summary>
/// 窗口级装配的**计数板**（唯一账本）：声明幂等、作用域可判、增量可取、缺值单源。
/// <para>为什么不继续用散落字段：40+ 个 <c>static long</c> 各自 <c>Interlocked</c>，既无法回答
/// 「这个数属于窗口还是进程」，也无法保证健康明细与 claim-scope 两份键表同步
/// （<c>Strategy.SingleImplementation</c> / <c>DimensionReductionGate</c> |L|=1）。</para>
/// <para>约束（由框架强制，不靠约定）：<see cref="MetricScope.Process"/> 的计数**禁止**写入逐窗口证据行；
/// 逐窗口视图一旦引用进程级键直接抛（<c>metric-scope-violation</c>），不得静默降级。</para>
/// </summary>
public sealed class MetricBoard
{
    private readonly object _gate = new();
    private readonly Dictionary<MetricKey, MetricCounter> _counters = new();
    private readonly Dictionary<MetricKey, long> _deltaBaseline = new();

    /// <summary>声明一个计数（同一身份重复声明返回同一实例；幂等）。</summary>
    public MetricCounter Declare(MetricKey key)
    {
        if (key.Name is null) throw new ArgumentException("计数键未初始化", nameof(key));
        lock (_gate)
        {
            if (!_counters.TryGetValue(key, out var counter))
            {
                counter = new MetricCounter(key);
                _counters[key] = counter;
            }

            return counter;
        }
    }

    /// <summary>声明并返回计数器（<see cref="MetricKey"/> 值语义重载）。</summary>
    public MetricCounter Declare(string name, MetricScope scope) => Declare(new MetricKey(name, scope));

    /// <summary>读当前值。</summary>
    public long Read(in MetricKey key) => Declare(key).Value;

    /// <summary>+1。</summary>
    public void Increment(in MetricKey key) => Declare(key).Increment();

    /// <summary>加增量。</summary>
    public void Add(in MetricKey key, long delta) => Declare(key).Add(delta);

    /// <summary>置零（清零语义保留：增量入口不会因此输出负值）。</summary>
    public void Reset(in MetricKey key) => Declare(key).Exchange(0);

    /// <summary>
    /// 取「距上一条已落盘行」的增量并推进基线；计数被清零/重建时以当前值为增量，**不出负值**。
    /// </summary>
    public long TakeDelta(in MetricKey key)
    {
        var current = Declare(key).Value;
        lock (_gate)
        {
            var last = _deltaBaseline.TryGetValue(key, out var known) ? known : 0;
            var delta = current - last;
            if (delta < 0) delta = current;
            _deltaBaseline[key] = current;
            return delta;
        }
    }

    /// <summary>
    /// 生成某个视图下的字段表（健康明细/证据行）。
    /// <para>窗口视图拒绝进程级键：这是 E4「进程计数进逐窗口行」的结构性闸，不是注释约定。</para>
    /// </summary>
    /// <param name="view">视图作用域（Window ⇒ 只接受窗口级键；Process ⇒ 不限）。</param>
    /// <param name="declarations">声明表（名称/取值/声明力）。</param>
    /// <exception cref="InvalidOperationException">窗口视图引用了进程级计数。</exception>
    public IReadOnlyDictionary<string, object?> Snapshot(MetricScope view, IReadOnlyList<Declaration> declarations)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        var snapshot = new Dictionary<string, object?>(declarations.Count, StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            if (view == MetricScope.Window && IsProcessOnly(declaration.Name))
            {
                throw new InvalidOperationException(
                    "metric-scope-violation: '" + declaration.Name
                    + "' 是进程级计数，不得写入逐窗口视图（E4；请改用窗口级键或移到进程级汇总）。");
            }

            snapshot[declaration.Name] = declaration.Value ?? MetricAbsent.Dash;
        }

        return snapshot;
    }

    /// <summary>该名称是否只以进程级登记（窗口视图的拒绝判据）。</summary>
    private bool IsProcessOnly(string name)
    {
        lock (_gate)
        {
            var process = false;
            var window = false;
            foreach (var pair in _counters)
            {
                if (!string.Equals(pair.Key.Name, name, StringComparison.Ordinal)) continue;
                if (pair.Key.Scope == MetricScope.Process) process = true;
                else window = true;
            }

            return process && !window;
        }
    }
}
