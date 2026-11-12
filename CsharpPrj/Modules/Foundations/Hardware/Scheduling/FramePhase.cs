namespace Modules.Hardware.Scheduling;

/// <summary>
/// 一帧内的固定相位。<para>顺序由帧泵保证；本类型只做身份，不承载顺序表。</para>
/// </summary>
public enum FramePhase
{
    /// <summary>输入采集（消息泵车道，只允许短工作）。</summary>
    Input,

    /// <summary>模拟步进。</summary>
    Simulate,

    /// <summary>派生视图/投影（ECS 同步、统计）。</summary>
    Derive,

    /// <summary>可见性规划（宿主投递到 Layout 车道）。</summary>
    PlanVisibility,

    /// <summary>主线程物化（载荷缓存未命中才计数）。</summary>
    Materialize,

    /// <summary>命令编码（渲染单元与批次）。</summary>
    Encode,

    /// <summary>GPU 上传（EngineIo 车道）。</summary>
    Upload,

    /// <summary>提交与上屏（EngineIo 车道）。</summary>
    Submit,

    /// <summary>呈现。</summary>
    Present
}
