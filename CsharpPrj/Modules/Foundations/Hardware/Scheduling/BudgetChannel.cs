namespace Modules.Hardware.Scheduling;

/// <summary>
/// 预算通道。前四项与既有 <c>FrameBudget</c> 的计数维度一一对应；毫秒单列，GPU 侧单独成组。
/// <para>通道只做身份：额度由 <see cref="PhaseQuota"/> 显式给出，不在本类型内置数字。</para>
/// </summary>
public enum BudgetChannel
{
    /// <summary>驻留进入（块/轮）。</summary>
    ResidentEnter,

    /// <summary>主线程物化（块/帧）。</summary>
    Materialize,

    /// <summary>网格作业提交（块/帧）。</summary>
    MeshSubmit,

    /// <summary>网格完成提交/上传（块/帧）。</summary>
    MeshCommit,

    /// <summary>物化毫秒预算（按块截断的时间型哑口）。</summary>
    MeshBuildMilliseconds,

    /// <summary>可见性规划耗时。</summary>
    PlanVisibility,

    /// <summary>渲染单元绘制数。</summary>
    EncodeDraw,

    /// <summary>GPU 上传字节数。</summary>
    GpuUploadBytes,

    /// <summary>帧内临时目标字节数（含 MSAA 解析）。</summary>
    TransientBytes
}
