#nullable enable

using System;

namespace Strategy.SurfaceHosting.Metrics;

/// <summary>计数作用域：窗口级事实不得与进程级事实混进同一条逐窗口证据行。</summary>
public enum MetricScope
{
    /// <summary>窗口级：只描述某一个目标窗口（随窗口创建/销毁）。</summary>
    Window = 0,

    /// <summary>进程级：跨窗口累计，只允许进进程级汇总，不得进逐窗口行。</summary>
    Process = 1,
}

/// <summary>
/// 一个计数/度量的**声明身份**（名称 + 作用域）。
/// <para>作用域是结构事实，不是注释约定：<see cref="MetricBoard.Snapshot"/> 会在写入逐窗口视图时
/// 拒绝进程级键（<c>AX.NoSilentOutlet</c> / <c>SEP.JudgmentCarrierStructural</c>）。</para>
/// </summary>
public readonly struct MetricKey : IEquatable<MetricKey>
{
    public MetricKey(string name, MetricScope scope)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("计数名不能为空", nameof(name));
        Name = name;
        Scope = scope;
    }

    /// <summary>受控名（同一作用域内唯一）。</summary>
    public string Name { get; }

    /// <summary>作用域。</summary>
    public MetricScope Scope { get; }

    public bool Equals(MetricKey other)
        => Scope == other.Scope && string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is MetricKey other && Equals(other);

    public override int GetHashCode()
        => HashCode.Combine((int)Scope, StringComparer.Ordinal.GetHashCode(Name ?? string.Empty));

    public override string ToString() => Scope + ":" + Name;
}

/// <summary>
/// 单个计数器的唯一写面（只暴露原子操作，不暴露可写字段）。
/// </summary>
public sealed class MetricCounter
{
    private long _value;

    internal MetricCounter(MetricKey key) => Key = key;

    /// <summary>声明身份。</summary>
    public MetricKey Key { get; }

    /// <summary>当前值。</summary>
    public long Value => System.Threading.Interlocked.Read(ref _value);

    /// <summary>+1。</summary>
    public void Increment() => System.Threading.Interlocked.Increment(ref _value);

    /// <summary>加一个增量（0 不写，避免无意义的内存序）。</summary>
    public void Add(long delta)
    {
        if (delta != 0) System.Threading.Interlocked.Add(ref _value, delta);
    }

    /// <summary>置为指定值（清零/重建用）。</summary>
    public void Exchange(long value) => System.Threading.Interlocked.Exchange(ref _value, value);
}
