namespace Modules.Frameworks.MotionKernel;

/// <summary>
/// 单调时钟与 dt 钳制：时间由调用方注入（引擎帧时间），本类不读 <c>DateTime.Now</c>（确定性）。
/// <para>首帧 dt = 0（无参照帧），回退的 time 视为 0 增量，避免负 dt 把动画拉回。</para>
/// </summary>
public sealed class MotionClock
{
    private double _last = double.NaN;

    /// <summary>最近一次被接受的注入时间（未推进时为 0）。</summary>
    public double Now { get; private set; }

    /// <summary>推进到 <paramref name="now"/> 并返回本帧 dt（秒，已钳制）。</summary>
    public double Advance(double now, double maxDtSeconds = 0.1)
    {
        if (double.IsNaN(now) || double.IsInfinity(now)) return 0.0;

        double dt = double.IsNaN(_last) ? 0.0 : now - _last;
        if (dt < 0.0) dt = 0.0;
        if (maxDtSeconds > 0.0 && dt > maxDtSeconds) dt = maxDtSeconds;

        _last = now;
        Now = now;
        return dt;
    }

    /// <summary>复位（脱离/重新附着时调用）：下一次推进重新以 dt=0 起算。</summary>
    public void Reset()
    {
        _last = double.NaN;
        Now = 0.0;
    }
}
