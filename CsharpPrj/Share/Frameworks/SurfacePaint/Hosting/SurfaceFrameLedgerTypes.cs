#nullable enable

// 阻断类别**唯一权威** = 契约层 Share.Conversation.Rendering.Surface.Contract.SurfaceBlockedKind（6 值）。
// 本命名空间不再自持同名枚举：同名双定义会让「UI 忙 / 源死」按不同值序落进内核下标桶而静默错位。
using SurfaceBlockedKind = Share.Conversation.Rendering.Surface.Contract.SurfaceBlockedKind;

namespace Share.SurfacePaint.Hosting;

/// <summary>帧标识（三段账的稳定主键；同一帧同一段最多记一次）。</summary>
/// <param name="Value">单调递增序号。</param>
public readonly record struct SurfaceFrameId(long Value);
