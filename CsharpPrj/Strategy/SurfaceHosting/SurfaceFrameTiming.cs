using System;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 帧管线分段计时开关：默认开启（诊断期需要真数据），`SURFACE_FRAME_TIMING=0/false/off` 关闭。
/// <para>关闭 ⇒ 不取时间戳、不写 timing 行；测量本身只读 <see cref="System.Diagnostics.Stopwatch"/> 计数器，不分配。</para>
/// </summary>
public static class SurfaceFrameTiming
{
    /// <summary>是否记录分段耗时。</summary>
    public static readonly bool Enabled = ReadSwitch();

    /// <summary>高精度时间戳（无分配）。</summary>
    public static long Timestamp() => System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>时间戳差值 → 毫秒（无分配）。</summary>
    public static double ElapsedMs(long started)
        => (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0
           / System.Diagnostics.Stopwatch.Frequency;

    private static bool ReadSwitch()
    {
        var raw = Environment.GetEnvironmentVariable("SURFACE_FRAME_TIMING");
        if (raw is null) return true;
        return !(raw.Equals("0", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                 || raw.Equals("off", StringComparison.OrdinalIgnoreCase));
    }
}
