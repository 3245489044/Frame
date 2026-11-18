namespace Modules.Frameworks.MotionKernel;

/// <summary>
/// 沿路径的标量推进：<c>T ∈ [0,1]</c>，每秒推进 <c>speed / length</c>。
/// <para>纯数学，无状态；长度非正或速度非正时视为"已到底/不推进"，由调用方决定出口（不猜）。</para>
/// </summary>
public static class FlowAdvance
{
    /// <summary>推进一帧：返回新的 T（已钳制到 [0,1]）。</summary>
    public static float Step(float t, double dt, float speedPerSecond, float lengthCm)
    {
        float current = Math.Clamp(t, 0f, 1f);
        if (lengthCm <= 1e-4f || speedPerSecond <= 0f || dt <= 0.0) return current;

        float delta = (float)(speedPerSecond * dt / lengthCm);
        return Math.Clamp(current + delta, 0f, 1f);
    }

    /// <summary>是否已抵达终点（默认容差 1e-3）。</summary>
    public static bool IsArrived(float t, float eps = 1e-3f) => t >= 1f - MathF.Abs(eps);
}
