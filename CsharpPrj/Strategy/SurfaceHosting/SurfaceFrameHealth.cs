#nullable enable

using System.Threading;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 窗口帧健康读数（启动报告/诊断用，只写不参与渲染决策）：把「有没有合成帧」「会话是否打开」
/// 「最近一次不可用原因」收敛为一处可读事实，避免只能从日志里数 <c>surface-frame-module-unavailable</c>。
/// </summary>
public static class SurfaceFrameHealth
{
    private static long _composedFrames;
    private static string? _sessionView;
    private static string? _lastBlockedReason;

    /// <summary>累计合成帧数（每拍成功调用合成器即 +1，含内容未变化的拍）。</summary>
    public static long ComposedFrames => Interlocked.Read(ref _composedFrames);

    /// <summary>当前已打开的帧会话视图键（null ⇒ 尚未打开）。</summary>
    public static string? SessionView => Volatile.Read(ref _sessionView);

    /// <summary>最近一次不可用原因（会话打开后清空）。</summary>
    public static string? LastBlockedReason => Volatile.Read(ref _lastBlockedReason);

    internal static void RecordComposed() => Interlocked.Increment(ref _composedFrames);

    internal static void RecordSessionOpen(string view)
    {
        Volatile.Write(ref _sessionView, view);
        Volatile.Write(ref _lastBlockedReason, null);
    }

    internal static void RecordBlocked(string reason) => Volatile.Write(ref _lastBlockedReason, reason);
}
