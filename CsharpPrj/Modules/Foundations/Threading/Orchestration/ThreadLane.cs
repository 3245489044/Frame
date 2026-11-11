namespace Modules.Threading.Orchestration;

/// <summary>
/// 线程车道：业务只声明工作落在哪条车道，线程模型（并发/队列/预算/交付）由运行时拥有。
/// <para>车道集合固定 6 条；新增车道须过 LanePolicy 门禁与架构评审（防「每条链一条车道」的过度设计）。</para>
/// </summary>
public enum ThreadLane
{
    /// <summary>消息泵车道：只允许 Cost=Low 的短工作（控件采集/贴图/句柄创建）。</summary>
    Ui,

    /// <summary>刷新节律车道：承载 TickAsync 类控制流，单工作项单拍。</summary>
    Refresh,

    /// <summary>帧合成车道：长 CPU 工作（整帧合成/逐卡面），按窗口合并、过代际丢弃。</summary>
    Compose,

    /// <summary>布局车道：渲染请求/plan 计算，按 scope 合并（latest-wins）。</summary>
    Layout,

    /// <summary>引擎 IO 车道：光采样、取帧、回读；固定 worker 保证 GPU/引擎亲和。</summary>
    EngineIo,

    /// <summary>后台车道：启动相位、HTML 装配、文件加载等与 UI 无亲和的活。</summary>
    Background
}
