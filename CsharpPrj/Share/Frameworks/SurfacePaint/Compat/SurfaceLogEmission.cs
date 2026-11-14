#nullable enable

using System;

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

    /// <summary>单卡路径输出帧段预建失败的受控键（池容量拒绝 / 建段失败，按成因分列）。</summary>
    public const string FrameSectionFallbackKey = "engine.frame-section.fallback";

    /// <summary>段池预算变化（形状集合/卡数/淘汰）的受控键；只在形状集合变化时发一条。</summary>
    public const string PoolBudgetKey = "engine.pool.budget";

    /// <summary>「帧已合成」明细行的受控键（首 3 帧 / 可见化字段变化必发，其余按 <see cref="FrameComposedMs"/> 兜底）。</summary>
    public const string FrameComposedKey = "surface.frame.composed";

    /// <summary>合成分段计时行的受控键（首 3 帧 / 慢帧必发，其余按 <see cref="FrameSegmentsMs"/> 兜底）。</summary>
    public const string FrameSegmentsKey = "surface.frame.compose.segments";

    /// <summary>背板分层汇总行的受控键（签名变化才发；无窗口兜底）。</summary>
    public const string BackdropSummaryKey = "surface.backdrop.layer.summary";

    /// <summary>缓存账心跳的受控键（进程级心跳，不按窗口分桶）。</summary>
    public const string CacheBeatKey = "surface.frame.cache";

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

    /// <summary>单卡路径帧段预建失败窗口（与批量回退同一量级，避免逐卡刷）。</summary>
    public const int FrameSectionFallbackMs = 5000;

    /// <summary>段池预算变化的兜底窗口（正常路径由 force 在形状变化时立即发）。</summary>
    public const int PoolBudgetMs = 1000;

    /// <summary>「帧已合成」的兜底窗口（与原 <c>_lastComposedLogMs</c> 的 1s 一致）。</summary>
    public const int FrameComposedMs = 1000;

    /// <summary>合成分段计时行的兜底窗口（与原 <c>_lastSegmentsLogMs</c> 的 1s 一致）。</summary>
    public const int FrameSegmentsMs = 1000;

    /// <summary>缓存账心跳窗口（与原 <c>CacheBeatIntervalMs</c> 的 5s 一致）。</summary>
    public const int CacheBeatMs = 5000;

    /// <summary>启动期必打的前若干代（原各点手写的 <c>generation &lt;= 3</c>；启动证据不抽样）。</summary>
    public const int FrameBurstGenerations = 3;

    /// <summary>慢帧判据（合成分段耗时 ≥ 1s 必打；慢帧不抽样）。</summary>
    public const int SlowFrameMs = 1000;

    /// <summary>表面降级日志的折叠窗口（<see cref="SurfaceDegradationLog"/>）。</summary>
    public const int DegradedMs = 5000;

    /// <summary>「快照面缺失」报告的受控键（<c>SkinDecorator_skipped</c> 的发射闸）。</summary>
    public const string SkippedReportKey = "SkinDecorator.skipped";

    /// <summary>「快照面缺失」首段逐条落盘的条数（之后转入窗口限频）。</summary>
    public const int SkippedReportBurst = 3;

    /// <summary>「快照面缺失」首段之后的窗口（与原手写「每 5s 一条」一致）。</summary>
    public const int SkippedReportMs = 5000;

    /// <summary>受控键：<c>{事实}|{主体}</c>；主体为空 ⇒ 全局桶（禁把时间戳/尺寸等易变值放进主体）。</summary>
    public static string Key(string messageId, string? subject)
        => string.IsNullOrEmpty(subject) ? messageId : messageId + "|" + subject;

    /// <summary>窗口内是否允许发射（固定窗口，转发单一实现）。</summary>
    public static bool ShouldEmit(string messageId, int windowMs, string? subject = null)
        => Common.Diagnostics.LogEmissionGate.ShouldEmit(Key(messageId, subject), windowMs);

    /// <summary>
    /// 窗口内是否允许发射；<paramref name="force"/>=true ⇒ 本条必发并把窗口起点重置到本次
    /// （首 N 帧 / 慢帧 / 必见事实），其余帧仍按 <paramref name="windowMs"/> 兜底。
    /// </summary>
    public static bool ShouldEmitForced(string messageId, int windowMs, bool force, string? subject = null)
        => Common.Diagnostics.LogEmissionGate.ShouldEmit(Key(messageId, subject), windowMs, 1, force);

    /// <summary>
    /// 变化必发 + 窗口兜底：<paramref name="fingerprint"/> 与上次放行不同 ⇒ 必发；
    /// 相同 ⇒ 按 <paramref name="windowMs"/> 兜底（≤0 ⇒ 纯「变化才发」）。
    /// </summary>
    public static bool ShouldEmitChanged(
        string messageId, string? subject, string? fingerprint, int windowMs, bool force = false)
        => Common.Diagnostics.LogEmissionGate.ShouldEmitChanged(Key(messageId, subject), fingerprint, windowMs, force);

    /// <summary>取走并清零该键窗口内被折叠的条数（用于「首见一条 + 折叠 N 条」）。</summary>
    public static long ConsumeSuppressed(string messageId, string? subject = null)
        => Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(Key(messageId, subject));

    /// <summary>取走指针成员合并的折叠数（事件合并的计数，随下一帧 timing 回填；调用点不再直接持有键）。</summary>
    /// <param name="subject">窗口键（空 ⇒ 全局桶）。</param>
    public static long ConsumePointerSuppressed(string? subject = null)
        => ConsumeSuppressed(PointerCoalesceKey, subject);

    /// <summary>
    /// 「窗口判定 → 取走折叠数」两步的唯一实现（判定与取走必须成对，且顺序固定）。
    /// <para><see cref="Emit"/> 与 <see cref="ShouldEmitBurstThenWindow"/> 都经这里，
    /// 避免同一对步骤在多个入口各写一遍后再慢慢漂移。</para>
    /// </summary>
    /// <param name="messageId">闸的受控键前缀。</param>
    /// <param name="windowMs">窗口毫秒。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="suppressed">本条放行时被抑制的累计条数；未放行 ⇒ 0。</param>
    /// <returns>true ⇒ 本条放行。</returns>
    private static bool TryConsume(string messageId, int windowMs, string? subject, out long suppressed)
    {
        suppressed = 0;
        if (!ShouldEmit(messageId, windowMs, subject)) return false;

        suppressed = ConsumeSuppressed(messageId, subject);
        return true;
    }

    /// <summary>
    /// 声明式发射（**四步的唯一编排点**）：窗口判定 → 取走折叠数 → 折叠行 → 主行。
    /// <para>调用点只给「怎么落盘」（两个委托），不再各自拼 <see cref="ShouldEmit"/> + <see cref="ConsumeSuppressed"/>
    /// 的顺序——顺序写错会让折叠数丢失或重复回填（禁静默省略）。</para>
    /// <para><paramref name="force"/>=true 表示该事实必须逐条可见（如采集封送超时放弃），但仍会取走折叠数并回填。</para>
    /// </summary>
    /// <param name="messageId">主行 msgId（同时是闸的受控键前缀）。</param>
    /// <param name="windowMs">窗口毫秒（≤0 ⇒ 不限频）。</param>
    /// <param name="subject">主体（窗口/控件键；空 ⇒ 全局桶）。</param>
    /// <param name="force">true ⇒ 绕过窗口，本条必发。</param>
    /// <param name="emitFold">折叠行落盘（source, windowMs, suppressed），仅在 suppressed &gt; 0 时调用。</param>
    /// <param name="emitMain">主行落盘（suppressed），本条放行时调用一次。</param>
    /// <returns>true ⇒ 本次主行已落盘；false ⇒ 被窗口抑制（调用方不得再记账为「已发射」）。</returns>
    public static bool Emit(
        string messageId,
        int windowMs,
        string? subject,
        bool force,
        Action<string, int, long> emitFold,
        Action<long> emitMain)
    {
        long suppressed;
        if (force)
        {
            suppressed = ConsumeSuppressed(messageId, subject);
        }
        else if (!TryConsume(messageId, windowMs, subject, out suppressed))
        {
            return false;
        }

        if (suppressed > 0) emitFold(messageId, windowMs, suppressed);
        emitMain(suppressed);
        return true;
    }

    /// <summary>
    /// 「首 N 条逐条 + 之后每窗口一条」的发射判定：把原手写的 <c>_skippedEmitted &gt;= 3 &amp;&amp; now - last &lt; 5000</c>
    /// 表达为**两个受控键**的组合，机制仍是 <see cref="Common.Diagnostics.LogEmissionGate"/>（无第二套限频实现）。
    /// <para>首段键窗口取 <c>int.MaxValue</c>：永不重置 ⇒ 最多放行 N 条；之后由窗口键接管。</para>
    /// </summary>
    /// <param name="messageId">主行 msgId。</param>
    /// <param name="burstCount">首段逐条条数（&lt;1 视为纯窗口限频）。</param>
    /// <param name="windowMs">首段之后的窗口毫秒。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="suppressed">本条落盘时被抑制的累计条数（不含本条）；未放行 ⇒ 0。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    public static bool ShouldEmitBurstThenWindow(
        string messageId, int burstCount, int windowMs, string? subject, out long suppressed)
    {
        suppressed = 0;
        if (burstCount <= 0)
        {
            return TryConsume(messageId, windowMs, subject, out suppressed);
        }

        var burstKey = Key(messageId + ".burst", subject);
        if (Common.Diagnostics.LogEmissionGate.ShouldEmit(burstKey, int.MaxValue, burstCount))
        {
            suppressed = Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(Key(messageId, subject));
            return true;
        }

        if (!ShouldEmit(messageId, windowMs, subject)) return false;
        suppressed = Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(burstKey)
                     + Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(Key(messageId, subject));
        return true;
    }

    /// <summary>「快照面缺失」报告闸（首 3 条逐条，之后每 5s 一条；键与窗口集中在上面三个常量）。</summary>
    /// <param name="suppressed">本条落盘时被抑制的累计条数（不含本条）。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    public static bool TryEmitSkippedReport(out long suppressed)
        => ShouldEmitBurstThenWindow(SkippedReportKey, SkippedReportBurst, SkippedReportMs, null, out suppressed);
}
