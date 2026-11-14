#nullable enable

namespace Share.SurfacePaint.Hosting;

/// <summary>帧标识（三段账的稳定主键；同一帧同一段最多记一次）。</summary>
/// <param name="Value">单调递增序号。</param>
public readonly record struct SurfaceFrameId(long Value);

/// <summary>帧阻断类别（活性可归因；只有 <see cref="NoUiOpportunity"/> 允许升级为帧源失活）。</summary>
public enum SurfaceBlockedKind
{
    /// <summary>没有 UI 机会（窗口不可见/未激活）。</summary>
    NoUiOpportunity = 0,

    /// <summary>排队等待（UI 忙）。</summary>
    QueueWait = 1,

    /// <summary>执行超时。</summary>
    ExecTime = 2,
}
