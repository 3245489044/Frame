namespace Modules.Frameworks.MotionKernel;

/// <summary>
/// 观感时长常量（唯一真源）：显形/分离/脉冲/物料穿行与帧 dt 上限只在这里声明。
/// <para>调用方只转发常量（或从声明读入后注入），禁在业务工程再写一份字面量（改一处即全改）。</para>
/// </summary>
public static class MotionDefaults
{
    /// <summary>节点显形时长（秒）。</summary>
    public const float RevealSeconds = 0.35f;

    /// <summary>端口分离/贴合时长（秒）。</summary>
    public const float SeparationSeconds = 0.28f;

    /// <summary>脉冲淡出时长（秒）。</summary>
    public const float PulseSeconds = 0.6f;

    /// <summary>物料穿过一条链条的时长（秒）：进度单位 = 1/秒 × 时长。</summary>
    public const float ItemTraverseSeconds = 1.8f;

    /// <summary>单帧 dt 上限（秒）：时钟跳变时钳制，避免动画瞬跳。</summary>
    public const double MaxFrameDeltaSeconds = 0.1;
}
