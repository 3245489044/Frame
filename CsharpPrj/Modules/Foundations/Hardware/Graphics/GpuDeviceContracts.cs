namespace Modules.Hardware.Graphics;

/// <summary>设备能力事实（由后端从适配器查询后填写，不在此探测）。</summary>
public readonly record struct GpuCapabilities(
    string AdapterName,
    long DedicatedMemoryBytes,
    int MaxSampleCount,
    int MaxTextureSize,
    bool SupportsCompute)
{
    public static GpuCapabilities Unknown => new("unknown", 0, 1, 0, false);
}

/// <summary>提交栅栏：用于代际回收（等 fence 完成才允许 Dispose 旧资源）。</summary>
public interface IGpuFence
{
    long FrameIndex { get; }

    bool IsCompleted { get; }

    /// <summary>阻塞至完成；只允许在提交车道调用（不得在 UI 消息泵上等待）。</summary>
    void Wait();
}

/// <summary>一次提交的描述：帧号 + 是否上屏。上屏由帧泵唯一一次决定。</summary>
public readonly record struct SubmitDesc(long FrameIndex, bool Present);

/// <summary>
/// GPU 设备契约（平台中立）：只暴露资源域、上传队列、显存预算与提交栅栏。
/// <para>不包含交换链/渲染目标/着色器创建：这些仍由既有 <c>IRenderDevice</c> 承担，
/// 本契约只补"帧与资源生命周期"这一层缺口，避免第二套渲染抽象。</para>
/// </summary>
public interface IGpuDevice : System.IDisposable
{
    GpuCapabilities Capabilities { get; }

    IGpuMemoryBudget Memory { get; }

    IGpuUploadQueue Uploads { get; }

    IGpuFence Submit(in SubmitDesc desc);
}
