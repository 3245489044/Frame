#nullable enable

using System;
using System.Threading;
using Common.Diagnostics;
using Modules.Observe.Emission;
using Share.SurfacePaint.Hosting;

namespace Share.SurfacePaint.Compat;

/// <summary>
/// 表面降级行的**唯一落盘实现**（first / repeat 两种形态）：同 (reason, content) 在
/// <see cref="SurfaceLogEmission.DegradationHeartbeatMs"/> 窗口内只落一条，其余折叠计数。
/// <para>限频/去重统一经 <see cref="LogEmissionGate"/>（单一实现）；键空间与窗口都取自 <see cref="SurfaceLogEmission"/>，
/// 本类不再自带毫秒常量、也不再自拼键。帧泵 <c>LogDegraded</c> 只是本类的薄包装（补在途字段），不得另有落盘体。</para>
/// </summary>
public static class SurfaceDegradationLog
{
    private const string KeyPrefix = "surface.frame.degraded";

    private static long _emittedLines;
    private static long _foldedLines;

    /// <summary>实际落盘的降级行数（削减验收用）。</summary>
    public static long EmittedLines => Interlocked.Read(ref _emittedLines);

    /// <summary>被降级心跳窗口聚合掉的降级行数。</summary>
    public static long FoldedLines => Interlocked.Read(ref _foldedLines);

    // 键拼法与其它发射点同源（<see cref="SurfaceLogEmission.Key"/>）：{前缀}|{主体}，本处主体 = 原因|内容。
    private static string BuildKey(string reason, string content)
        => SurfaceLogEmission.Key(
            KeyPrefix,
            (string.IsNullOrEmpty(reason) ? "unknown" : reason) + "|" + (content ?? string.Empty));

    /// <summary>观测一次降级（不落盘；落盘的唯一入口是 <see cref="Write(string, string, int?)"/> 系列）。</summary>
    /// <param name="reason">降级原因码。</param>
    /// <param name="content">内容/主体（窗口、宿主 id 等）。</param>
    private static EmissionVerdict Observe(string reason, string content)
    {
        var key = BuildKey(reason, content);
        if (!LogEmissionGate.ShouldEmit(key, SurfaceLogEmission.DegradationHeartbeatMs))
        {
            Interlocked.Increment(ref _foldedLines);
            return new EmissionVerdict(false, false, 0, 0);
        }

        var folded = LogEmissionGate.ConsumeSuppressed(key);
        Interlocked.Increment(ref _emittedLines);
        return new EmissionVerdict(true, folded == 0, (int)Math.Min(int.MaxValue, folded), folded + 1L);
    }

    /// <summary>
    /// 落盘一条降级（经 <see cref="SurfaceCompatLog"/>）：首发写 <c>surface.frame.degraded</c>，
    /// 窗口到期写 <c>surface.frame.degraded.repeat</c> 并带折叠计数。
    /// </summary>
    /// <param name="reason">降级原因码。</param>
    /// <param name="content">内容/主体。</param>
    /// <param name="resubmitInFlight">仍在宽限期内的在途重提交键数（可观测字段；null = 调用方未提供，按未知渲染）。</param>
    public static void Write(string reason, string content, int? resubmitInFlight = null)
        => WriteCore(reason, content, resubmitInFlight, CompatSink);

    /// <summary>
    /// 落盘一条降级（**唯一实现**；落盘体与 <see cref="Write(string, string, int?)"/> 同一份）。
    /// <para>帧泵自带的日志端口经此落到同一份 first/repeat 体；端口为 null ⇒ 不落盘（与旧 <c>log?.Write</c> 同义）。</para>
    /// </summary>
    /// <param name="log">调用方日志端口（null ⇒ 不落盘）。</param>
    /// <param name="reason">降级原因码。</param>
    /// <param name="content">内容/主体。</param>
    /// <param name="resubmitInFlight">仍在宽限期内的在途重提交键数（null = 未知）。</param>
    public static void Write(ISurfaceEventLog? log, string reason, string content, int? resubmitInFlight = null)
    {
        Action<string, object>? sink = log is null ? null : log.Write;
        WriteCore(reason, content, resubmitInFlight, sink);
    }

    private static readonly Action<string, object> CompatSink =
        static (messageId, payload) => SurfaceCompatLog.Log(messageId, payload);

    private static void WriteCore(
        string reason, string content, int? resubmitInFlight, Action<string, object>? sink)
    {
        var verdict = Observe(reason, content);
        if (!verdict.Emit) return;

        if (verdict.First)
        {
            sink?.Invoke("surface.frame.degraded", new { reason, content, resubmitInFlight });
            return;
        }

        sink?.Invoke("surface.frame.degraded.repeat", new
        {
            reason,
            content,
            count = verdict.Folded + 1,
            resubmitInFlight,
        });
    }

    /// <summary>清空降频状态（测试/会话重建）。</summary>
    public static void Reset()
    {
        LogEmissionGate.Reset();
        Interlocked.Exchange(ref _emittedLines, 0);
        Interlocked.Exchange(ref _foldedLines, 0);
    }
}
