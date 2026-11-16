using System;

namespace MathematicalAlgorithms.Geometry;

/// <summary>
/// 装配/拆解动画的通用时间与幅度运算：显形进度、按速度收敛、长度/半径/透明度系数。
/// <para>只做标量数学，不持有节点状态；状态机（谁在动、动到哪）由调用方维护。</para>
/// </summary>
public static class AssemblyMotion
{
    /// <summary>线性进度（0..1）；duration 非正时直接完成。</summary>
    public static float Progress(double time, double startTime, float durationSeconds)
    {
        if (durationSeconds <= 1e-4f) return 1f;
        float value = (float)((time - startTime) / durationSeconds);
        return Math.Clamp(value, 0f, 1f);
    }

    /// <summary>以给定速度（每秒变化量）向目标收敛，返回新值。</summary>
    public static float Approach(float current, float target, float maxDelta)
    {
        float delta = Math.Clamp(target - current, -MathF.Abs(maxDelta), MathF.Abs(maxDelta));
        return Math.Clamp(current + delta, 0f, 1f);
    }

    /// <summary>显形缩放系数：Reveal=0 时为 minScale，Reveal=1 时为 1。</summary>
    public static float RevealScale(float reveal, float minScale = 0.45f)
    {
        float k = Math.Clamp(reveal, 0f, 1f);
        return minScale + (1f - minScale) * k;
    }

    /// <summary>显形透明度系数：Reveal=0 时为 minAlpha，Reveal=1 时为 1。</summary>
    public static float RevealAlpha(float reveal, float minAlpha = 0.25f)
    {
        float k = Math.Clamp(reveal, 0f, 1f);
        return minAlpha + (1f - minAlpha) * k;
    }

    /// <summary>分离时长度的外伸系数：Separation=1 时长度为 1 + amount。</summary>
    public static float SeparationLengthFactor(float separation, float amount = 0.45f)
        => 1f + Math.Clamp(separation, 0f, 1f) * amount;

    /// <summary>分离时端面/端口的半径放大系数：Separation=1 时为 1 + amount。</summary>
    public static float SeparationRadiusFactor(float separation, float amount = 0.35f)
        => 1f + Math.Clamp(separation, 0f, 1f) * amount;
}
