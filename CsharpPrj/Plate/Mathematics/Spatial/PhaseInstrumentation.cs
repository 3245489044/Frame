using System.Diagnostics;

namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 周期性采样门控：每 N 次调用放行一次（第一次放行），把「是否采集」从热路径里的就地 if
/// 收敛成一个可复用的值类型。
/// <para>语义固定为「采样拍完全采集、非采样拍一次取样都不做」，因此调用方不需要
/// 在循环里再判一遍开关：省下的比例就是 <c>(N-1)/N</c>。</para>
/// </summary>
public struct PeriodicSamplingGate
{
    /// <summary>默认节拍：每 60 拍采 1 拍（省 ≈98.3%，仍保留周期性归因样本）。</summary>
    public const int DefaultPeriod = 60;

    private readonly int _period;
    private int _remaining;

    /// <summary>
    /// 显式无参构造：结构体的 <c>new PeriodicSamplingGate()</c> 会优先绑定隐式零初始化构造，
    /// 而不是带可选参数的构造——不显式声明就会得到 <c>_period = 0</c>（等于每拍都采样）。
    /// </summary>
    public PeriodicSamplingGate() : this(DefaultPeriod)
    {
    }

    public PeriodicSamplingGate(int period)
    {
        _period = period > 0 ? period : 1;
        _remaining = 0;
    }

    /// <summary>记一次调用；返回本次是否应采集。首调用为 true。</summary>
    public bool ShouldSample()
    {
        if (_remaining <= 0)
        {
            _remaining = _period - 1;
            return true;
        }

        _remaining--;
        return false;
    }

    /// <summary>
    /// 同 <see cref="ShouldSample()"/>，但 <paramref name="force"/> 为 true 时强制采集并把节拍
    /// 重置为「本拍已采样」——显式诊断请求（<c>captureDiagnostics</c>）走的正是这条。
    /// </summary>
    public bool ShouldSample(bool force)
    {
        if (!force) return ShouldSample();
        _remaining = _period - 1;
        return true;
    }

    /// <summary>回到「下一次调用即采样」的初始节拍。</summary>
    public void Reset() => _remaining = 0;
}

/// <summary>
/// 门控成对时间取样：启用时 <see cref="Begin"/>/<see cref="End"/> 各取一次
/// <see cref="Stopwatch.GetTimestamp"/> 并累加差值；未启用时两者都是空操作（不取样、不累加）。
/// <para>同一实例可跨多次 Begin/End 累加，用于统计一个阶段在一帧内的总耗时
/// （如逐列的 2601 次成对取样）；<see cref="Marks"/> 是它实际发出的取样次数，
/// 供调用方按实测单次成本折算观测税，而不是假定它可忽略。</para>
/// <para>Begin 未配对 End 会得到错误差值——这是内部结构，调用点必须成对出现。</para>
/// </summary>
public struct PhaseClock
{
    private readonly bool _enabled;
    private long _start;
    private long _ticks;

    public PhaseClock(bool enabled)
    {
        _enabled = enabled;
        _start = 0;
        _ticks = 0;
        Marks = 0;
    }

    /// <summary>已发出的 <see cref="Stopwatch.GetTimestamp"/> 次数；未启用时恒 0。</summary>
    public int Marks { get; private set; }

    public void Begin()
    {
        if (!_enabled) return;
        _start = Stopwatch.GetTimestamp();
        Marks++;
    }

    public void End()
    {
        if (!_enabled) return;
        long now = Stopwatch.GetTimestamp();
        Marks++;
        long delta = now - _start;
        if (delta > 0) _ticks += delta;
    }

    /// <summary>累计耗时；未启用或没有正差值时为 <see cref="TimeSpan.Zero"/>。</summary>
    public TimeSpan Elapsed => _ticks <= 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(0, _ticks);
}
