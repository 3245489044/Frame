#nullable enable

using System;
using System.Threading;
using Common.Diagnostics;
using Modules.Observe.Emission;

namespace Share.SurfacePaint.Compat;

/// <summary>
/// 表面降级日志（**唯一降频实现**）：同 (reason, content) 5s 窗口内只落一条，其余折叠计数。
/// <para>帧泵与刷新渲染器共用同一闸：两条路径不再各写一份不折叠的同义行。</para>
/// <para>限频/去重统一经 <see cref="LogEmissionGate"/>（单一实现）；发射键空间 = 受控原因码 × 窗口/材质域，天然有界。</para>
/// </summary>
public static class SurfaceDegradationLog
{
    private const int FoldWindowMs = 5000;
    private const string KeyPrefix = "surface.frame.degraded";

    private static long _emittedLines;
    private static long _foldedLines;

    /// <summary>实际落盘的降级行数（削减验收用）。</summary>
    public static long EmittedLines => Interlocked.Read(ref _emittedLines);

    /// <summary>被 5s 窗口聚合掉的降级行数。</summary>
    public static long FoldedLines => Interlocked.Read(ref _foldedLines);

    private static string BuildKey(string reason, string content)
        => $"{KeyPrefix}|{(string.IsNullOrEmpty(reason) ? "unknown" : reason)}|{content ?? string.Empty}";

    /// <summary>观测一次降级（不落盘；供需要自选日志端口的调用方使用）。</summary>
    /// <param name="reason">降级原因码。</param>
    /// <param name="content">内容/主体（窗口、宿主 id 等）。</param>
    public static EmissionVerdict Observe(string reason, string content)
    {
        var key = BuildKey(reason, content);
        if (!LogEmissionGate.ShouldEmit(key, FoldWindowMs))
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
    {
        var verdict = Observe(reason, content);
        if (!verdict.Emit) return;

        if (verdict.First)
        {
            SurfaceCompatLog.Log("surface.frame.degraded", new { reason, content, resubmitInFlight });
            return;
        }

        SurfaceCompatLog.Log("surface.frame.degraded.repeat", new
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
