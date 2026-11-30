namespace MathematicalAlgorithms.Transport;

/// <summary>
/// 速度场停表算子（纯函数）：把低于停表阈值的数值残速归零，
/// 避免速度场停留在阈值附近的极限环里「永远略高于阈值、永不休眠」。
/// <para>判据取矢量模长 <c>|w| = sqrt(wx² + wy² + wz²)</c>：<c>|w| &lt; sleepSpeed</c> 的格三轴分量全部置 0，
/// 其余格保持不变；非有限速度不参与归零（交给平流算子按错值报出，不在此静默吞掉）。</para>
/// <para>遍历顺序固定（全网格升序 / 活动集加入顺序），不做并行归约，结果确定。</para>
/// </summary>
public static class VelocitySettle
{
    /// <summary>全网格速度死区；返回被清零的格数。<paramref name="sleepSpeed"/> 非正或非有限时不做处理。</summary>
    public static int Deadband(
        Span<double> wx, Span<double> wy, Span<double> wz, double sleepSpeed)
    {
        if (!(sleepSpeed > 0.0) || !double.IsFinite(sleepSpeed)) return 0;

        int total = Math.Min(wx.Length, Math.Min(wy.Length, wz.Length));
        double thresholdSq = sleepSpeed * sleepSpeed;
        int cleared = 0;

        for (int i = 0; i < total; i++)
        {
            double x = wx[i];
            double y = wy[i];
            double z = wz[i];
            // 取正向判据：NaN 不满足 < 阈值，自然跳过，不掩盖非法速度。
            if (!(x * x + y * y + z * z < thresholdSq)) continue;
            if (x == 0.0 && y == 0.0 && z == 0.0) continue;

            wx[i] = 0.0;
            wy[i] = 0.0;
            wz[i] = 0.0;
            cleared++;
        }

        return cleared;
    }

    /// <summary>活动集内速度死区（只访问给定格）；越界索引跳过。返回被清零的格数。</summary>
    public static int DeadbandActive(
        Span<double> wx, Span<double> wy, Span<double> wz,
        ReadOnlySpan<int> cells, double sleepSpeed)
    {
        if (!(sleepSpeed > 0.0) || !double.IsFinite(sleepSpeed)) return 0;

        int limit = Math.Min(wx.Length, Math.Min(wy.Length, wz.Length));
        double thresholdSq = sleepSpeed * sleepSpeed;
        int cleared = 0;

        for (int k = 0; k < cells.Length; k++)
        {
            int i = cells[k];
            if ((uint)i >= (uint)limit) continue;

            double x = wx[i];
            double y = wy[i];
            double z = wz[i];
            if (!(x * x + y * y + z * z < thresholdSq)) continue;
            if (x == 0.0 && y == 0.0 && z == 0.0) continue;

            wx[i] = 0.0;
            wy[i] = 0.0;
            wz[i] = 0.0;
            cleared++;
        }

        return cleared;
    }
}
