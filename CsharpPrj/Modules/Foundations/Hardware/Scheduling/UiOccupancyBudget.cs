using System.Threading;

namespace Modules.Hardware.Scheduling;

/// <summary>
/// 跨线程回写的 UI 占用预算（纯数字输入/输出）。
/// <para>只记录“启动期单阶段最长 UI 占用”，不读生命周期、不判断阶段：
/// 生命周期由调用方在启动/收口时推 <see cref="Begin"/>/<see cref="End"/> 两个事件；
/// 封送侧按 <see cref="HintMilliseconds"/> 放宽超时预算，不反查宿主内部阶段。</para>
/// <para>本类型不引用 WinForms/线程类型；同一实例被 UI 线程写、后台线程读。</para>
/// </summary>
public sealed class UiOccupancyBudget
{
    private readonly long _floorMs;
    private readonly long _marginMs;
    private readonly long _ceilingMs;
    private long _peakMs;
    private volatile bool _active;

    /// <param name="floorMs">提示下限（毫秒）；实测峰值低于它时按下限提示。</param>
    /// <param name="marginMs">在峰值之上追加的余量（毫秒）。</param>
    /// <param name="ceilingMs">提示上限（毫秒）。</param>
    public UiOccupancyBudget(long floorMs = 5000, long marginMs = 2000, long ceilingMs = 30000)
    {
        if (floorMs < 0) throw new ArgumentOutOfRangeException(nameof(floorMs));
        if (marginMs < 0) throw new ArgumentOutOfRangeException(nameof(marginMs));
        _ceilingMs = ceilingMs > floorMs ? ceilingMs : floorMs;
        _floorMs = floorMs;
        _marginMs = marginMs;
    }

    /// <summary>是否处于“可提示”区间（启动开始 → 启动收口）。</summary>
    public bool Active => _active;

    /// <summary>已记录的最大单阶段 UI 占用（毫秒）；无样本为 0。</summary>
    public long PeakMilliseconds => Interlocked.Read(ref _peakMs);

    /// <summary>一次启动开始时清零并进入“可提示”区间。</summary>
    public void Begin()
    {
        Interlocked.Exchange(ref _peakMs, 0);
        _active = true;
    }

    /// <summary>离开启动区间：提示归零（调用方沿用默认预算）。</summary>
    public void End() => _active = false;

    /// <summary>记录一段在 UI 线程上连续执行完的耗时（毫秒），只保留峰值；&lt;=0 忽略。</summary>
    public void Record(long stageMilliseconds)
    {
        if (stageMilliseconds <= 0) return;

        long current;
        while (stageMilliseconds > (current = Interlocked.Read(ref _peakMs)))
        {
            if (Interlocked.CompareExchange(ref _peakMs, stageMilliseconds, current) == current)
                return;
        }
    }

    /// <summary>
    /// 预算提示（毫秒）：可提示区间内返回 <c>clamp(max(峰值, 下限) + 余量, 下限, 上限)</c>，否则 0。
    /// </summary>
    public int HintMilliseconds
    {
        get
        {
            if (!_active) return 0;

            long value = Math.Max(PeakMilliseconds, _floorMs) + _marginMs;
            if (value > _ceilingMs) value = _ceilingMs;
            if (value < _floorMs) value = _floorMs;
            return (int)value;
        }
    }
}
