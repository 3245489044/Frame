#nullable enable

namespace Share.SurfacePaint.Compat;

/// <summary>
/// 表面链路限频窗口的**唯一出处**：窗口差异只在此声明，发射点不得再自带毫秒常量。
/// <para>执行体是 <see cref="Common.Diagnostics.LogEmissionGate"/>（限频/去重的单一实现）；
/// 本类只负责「哪个事实用哪个窗口、键怎么拼」，让窗口值集中可复算、抑制条数可回填。</para>
/// </summary>
public static class SurfaceLogEmission
{
    /// <summary>空拍并入窗口的受控键（窗口折叠数由调用方随下一条明细回填）。</summary>
    public const string FrameTimingKey = "frame.pipeline.timing.empty";

    /// <summary>指针成员合并的受控键（事件驱动合并，不是日志；折叠数随每帧 timing 回填）。</summary>
    public const string PointerCoalesceKey = "surface.pointer.coalesce";

    /// <summary>采集封送等待证据的受控键。</summary>
    public const string CaptureWaitKey = "frame.pipeline.capture.wait";

    /// <summary>合成线程归属证据的受控键。</summary>
    public const string ComposeThreadKey = "frame.pipeline.compose.thread";

    /// <summary>批量通道回退可见化的受控键。</summary>
    public const string BatchFallbackKey = "engine.batch.fallback";

    /// <summary>背景纹理发布汇总的受控键。</summary>
    public const string TexturePublishKey = "engine.texture.publish";

    /// <summary>指针成员合并窗口：同一窗口内多次移动只发布一次（原 <c>_lastPointerDirtyMs</c> 的 16ms）。</summary>
    public const int PointerCoalesceMs = 16;

    /// <summary>空拍并入窗口（与原 <c>_lastEmptyFrameLogMs</c> 的 1s 一致）。</summary>
    public const int FrameTimingMs = 1000;

    /// <summary>采集封送等待证据窗口。</summary>
    public const int CaptureWaitMs = 1000;

    /// <summary>合成线程归属证据窗口。</summary>
    public const int ComposeThreadMs = 1000;

    /// <summary>批量通道回退可见化窗口（原 <c>_lastBatchFallbackLogMs</c> 的 5s）。</summary>
    public const int BatchFallbackMs = 5000;

    /// <summary>背景纹理发布汇总窗口。</summary>
    public const int TexturePublishMs = 1000;

    /// <summary>表面降级日志的折叠窗口（<see cref="SurfaceDegradationLog"/>）。</summary>
    public const int DegradedMs = 5000;

    /// <summary>受控键：<c>{事实}|{主体}</c>；主体为空 ⇒ 全局桶（禁把时间戳/尺寸等易变值放进主体）。</summary>
    public static string Key(string messageId, string? subject)
        => string.IsNullOrEmpty(subject) ? messageId : messageId + "|" + subject;

    /// <summary>窗口内是否允许发射（固定窗口，转发单一实现）。</summary>
    public static bool ShouldEmit(string messageId, int windowMs, string? subject = null)
        => Common.Diagnostics.LogEmissionGate.ShouldEmit(Key(messageId, subject), windowMs);

    /// <summary>取走并清零该键窗口内被折叠的条数（用于「首见一条 + 折叠 N 条」）。</summary>
    public static long ConsumeSuppressed(string messageId, string? subject = null)
        => Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(Key(messageId, subject));
}
