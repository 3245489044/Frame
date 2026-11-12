namespace Modules.Hardware.Scheduling;

/// <summary>
/// 硬件档位：由宿主在设备创建后填写，作为预算分档的唯一输入。
/// <para>本类型不探测硬件，只承载已经测得/声明的事实；未知字段用显式的 0/1 表示，不猜测。</para>
/// </summary>
public readonly record struct HardwareProfile(
    string AdapterName,
    long DedicatedMemoryBytes,
    int MaxSampleCount,
    double FrameTargetMs,
    long UploadBytesPerFrame,
    long TransientBytesPerFrame)
{
    /// <summary>未探测档位：60 Hz 帧目标，其余字段显式归零（不是"未知即无限"）。</summary>
    public static HardwareProfile Unspecified => new(
        AdapterName: "unspecified",
        DedicatedMemoryBytes: 0,
        MaxSampleCount: 1,
        FrameTargetMs: 1000d / 60d,
        UploadBytesPerFrame: 4L * 1024 * 1024,
        TransientBytesPerFrame: 0);

    public bool HasAdapter => !string.IsNullOrWhiteSpace(AdapterName) && AdapterName != "unspecified";
}
