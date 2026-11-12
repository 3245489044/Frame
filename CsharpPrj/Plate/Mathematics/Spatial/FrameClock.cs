using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MathematicalAlgorithms.Spatial;

/// <summary>
/// 帧时钟唯一来源：原始墙钟 delta、钳制后 delta、仿真 delta、固定步数、帧序号、瞬时/滑动 FPS。
/// <para><b>单位约定（唯一）：</b>内部与对外主单位统一为「秒」（<see cref="double"/>，来自 <see cref="Stopwatch"/> 墙钟）；
/// 所有 <c>*Milliseconds</c> 成员只是由秒换算出来的展示值（<c>×<see cref="MillisecondsPerSecond"/></c>），
/// 不参与第二套计算，调用方不得再用自己的计时器算出另一组毫秒。</para>
/// <para><b>三个口径各司其职，不得互相替代：</b></para>
/// <list type="bullet">
///   <item><see cref="RawSeconds"/>：原始墙钟帧时，唯一统计口径（FPS、frameMsRaw）。</item>
///   <item><see cref="ClampedSeconds"/>：经 <see cref="FixedStepClock.ClampFrameDelta(float)"/> 钳制，
///   只用于相机积分/统计/状态写入——卡顿尖峰不会把视角或位移一次放大。</item>
///   <item><see cref="SimulationSeconds"/>：交给仿真的秒数。它按<b>原始</b>帧时进账、跨拍结转：
///   超过钳制上限的时间不会被丢掉，而是在后续拍按追赶预算消化（见 <see cref="FixedStepClock"/>）；
///   只有积压超上限才丢弃并计入 <see cref="DroppedSeconds"/>。</item>
/// </list>
/// <para><b>FPS 定义（唯一）：</b>滑动窗口 <see cref="FpsWindowSeconds"/>=1.0 s，取窗口内全部<b>原始</b>（未钳制）帧时；
/// <see cref="Fps"/> = 窗口帧数 / 窗口原始帧时之和（即原始帧时的倒数口径）。不使用钳制值，
/// 避免卡顿尖峰被 <see cref="FixedStepClock.MaxFrameDeltaSeconds"/> 上限掩盖。瞬时值见 <see cref="InstantFps"/>。</para>
/// <para>固定步数由本类持有的一份 <see cref="FixedStepClock"/> 按同一原始帧时折算；固定步长/最大步数
/// 必须由调用方显式传入（取自其唯一配置），本类不写任何默认阈值。</para>
/// </summary>
public sealed class FrameClock
{
    /// <summary>FPS 滑动窗口长度（秒）。所有入口共用这一个取值。</summary>
    public const double FpsWindowSeconds = 1.0;

    /// <summary>秒 → 毫秒换算常量（只用于展示字段，不做第二套计时）。</summary>
    public const double MillisecondsPerSecond = 1000.0;

    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly Queue<(double Raw, double Clamped)> _window = new();
    private readonly FixedStepClock? _fixedClock;
    private double _windowRawTotal;
    private double _windowClampedTotal;

    /// <param name="fixedDeltaSeconds">
    /// 固定步长（秒），必须取自调用方的唯一物理配置；≤0 表示不折算固定步数
    /// （<see cref="FixedSteps"/> 恒为 0，<see cref="SimulationSeconds"/> 退回钳制值）。
    /// </param>
    /// <param name="maxSubSteps">单帧最多步数（与调用方物理配置一致）。</param>
    public FrameClock(float fixedDeltaSeconds = 0f, int maxSubSteps = 1)
    {
        if (fixedDeltaSeconds > 0f)
            _fixedClock = new FixedStepClock(fixedDeltaSeconds, maxSubSteps, FixedStepClock.MaxFrameDeltaSeconds);
    }

    /// <summary>已采样的帧序号（从 0 开始，采样一次加一）。</summary>
    public long FrameIndex { get; private set; }

    /// <summary>最近一帧的原始墙钟帧时（秒，未钳制）。</summary>
    public double RawSeconds { get; private set; }

    /// <summary>最近一帧的钳制后帧时（秒，经 <see cref="FixedStepClock.ClampFrameDelta(float)"/>）。</summary>
    public double ClampedSeconds { get; private set; }

    /// <summary>
    /// 最近一帧交给仿真的秒数（秒）：以原始帧时进账、跨拍结转，只有积压超上限才丢。
    /// <para>这是 <see cref="Tick"/>/<see cref="Sample"/> 的返回值，也是下游（物理、交互、持久化定时器）
    /// 唯一应当累加的 dt。</para>
    /// </summary>
    public double SimulationSeconds { get; private set; }

    /// <summary>最近一帧因积压超过上限被显式丢弃的秒数（0 ⇒ 时间只是结转，没有丢）。</summary>
    public double DroppedSeconds { get; private set; }

    /// <summary>最近一帧的原始帧时（毫秒，展示用）。</summary>
    public double RawMilliseconds => RawSeconds * MillisecondsPerSecond;

    /// <summary>最近一帧的钳制后帧时（毫秒，展示用）。</summary>
    public double ClampedMilliseconds => ClampedSeconds * MillisecondsPerSecond;

    /// <summary>最近一帧经固定步时钟折算出的步数（0 ⇒ 本帧不动；卡顿追赶时可超过配置的 MaxSubSteps）。</summary>
    public int FixedSteps { get; private set; }

    /// <summary>瞬时 FPS：1 / 最近一帧原始秒（无帧时为 0）。</summary>
    public double InstantFps => RawSeconds > 0d ? 1d / RawSeconds : 0d;

    /// <summary>滑动窗口 FPS（唯一定义：原始帧时、1 s 窗口、帧数 / 原始帧时之和）。</summary>
    public double Fps => _windowRawTotal > 0d ? _window.Count / _windowRawTotal : 0d;

    /// <summary>窗口内原始帧时均值（毫秒）。</summary>
    public double AverageRawMilliseconds
        => _window.Count > 0 ? _windowRawTotal / _window.Count * MillisecondsPerSecond : 0d;

    /// <summary>窗口内钳制后帧时均值（毫秒，仅供对照，不参与 FPS）。</summary>
    public double AverageClampedMilliseconds
        => _window.Count > 0 ? _windowClampedTotal / _window.Count * MillisecondsPerSecond : 0d;

    /// <summary>窗口内最慢一帧的原始帧时（毫秒）。</summary>
    public double MaxRawMilliseconds
    {
        get
        {
            double max = 0d;
            foreach (var sample in _window)
                if (sample.Raw > max) max = sample.Raw;
            return max * MillisecondsPerSecond;
        }
    }

    /// <summary>窗口内最快一帧的原始帧时（毫秒）。</summary>
    public double MinRawMilliseconds
    {
        get
        {
            double min = double.MaxValue;
            foreach (var sample in _window)
                if (sample.Raw < min) min = sample.Raw;
            return min == double.MaxValue ? 0d : min * MillisecondsPerSecond;
        }
    }

    /// <summary>
    /// 采样一帧：读取墙钟 → 归一化 → 钳制（相机口径）→ 固定步折算与结转（仿真口径）→ 入窗口。
    /// </summary>
    /// <returns>本拍交给仿真的 delta（秒，见 <see cref="SimulationSeconds"/>）。</returns>
    public float Tick()
    {
        double rawSeconds = _watch.Elapsed.TotalSeconds;
        _watch.Restart();
        Sample(rawSeconds);
        return (float)SimulationSeconds;
    }

    /// <summary>
    /// 用给定原始帧时采样（供已有墙钟读数的入口；正常路径应调用 <see cref="Tick"/>）。
    /// </summary>
    /// <returns>本拍交给仿真的 delta（秒）。</returns>
    public float Sample(double rawSeconds)
    {
        if (double.IsNaN(rawSeconds) || rawSeconds < 0d) rawSeconds = 0d;
        RawSeconds = rawSeconds;
        ClampedSeconds = FixedStepClock.ClampFrameDelta((float)rawSeconds);

        if (_fixedClock is not null)
        {
            // 原始帧时进账：被帧级钳掉的部分不丢，由时钟跨拍结转（追赶预算 + 有界丢弃）。
            FixedSteps = _fixedClock.Advance(rawSeconds);
            SimulationSeconds = _fixedClock.LastSimulationSeconds;
            DroppedSeconds = _fixedClock.DroppedSeconds;
        }
        else
        {
            // 未配置固定步（≤0）：不折算步数，仿真口径退回钳制值。
            FixedSteps = 0;
            SimulationSeconds = ClampedSeconds;
            DroppedSeconds = 0d;
        }

        FrameIndex++;
        PushWindow(rawSeconds, ClampedSeconds);
        return (float)SimulationSeconds;
    }

    private void PushWindow(double rawSeconds, double clampedSeconds)
    {
        _window.Enqueue((rawSeconds, clampedSeconds));
        _windowRawTotal += rawSeconds;
        _windowClampedTotal += clampedSeconds;

        // 保留「覆盖至少 1 s 的最短后缀」：窗口一旦超过 1 s 就丢掉最旧的样本，直到剩余部分不再覆盖 1 s。
        while (_window.Count > 1)
        {
            var oldest = _window.Peek();
            double remainingRaw = _windowRawTotal - oldest.Raw;
            if (remainingRaw < FpsWindowSeconds) break;
            _window.Dequeue();
            _windowRawTotal = remainingRaw;
            _windowClampedTotal -= oldest.Clamped;
        }
    }
}
