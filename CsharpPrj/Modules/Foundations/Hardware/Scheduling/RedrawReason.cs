using System;

namespace Modules.Hardware.Scheduling;

/// <summary>
/// 请求补帧的原因。位标志只做身份：帧泵不解释语义，只把它交给宿主的空闲判定。
/// </summary>
[Flags]
public enum RedrawReason
{
    /// <summary>无补帧请求。</summary>
    None = 0,

    /// <summary>平台输入（鼠标/键盘/滚轮）。</summary>
    Input = 1 << 0,

    /// <summary>表面尺寸变化（resize）。</summary>
    Resize = 1 << 1,

    /// <summary>相机位姿变化。</summary>
    Camera = 1 << 2,

    /// <summary>世界内容变化（编辑/流式换代）。</summary>
    Content = 1 << 3,

    /// <summary>设备恢复后重建资源。</summary>
    Recovery = 1 << 4,

    /// <summary>调用方显式请求（取证/压测）。</summary>
    Explicit = 1 << 5,
}
