#nullable enable

using System;
using Modules.Observe.Emission;

namespace Share.SurfacePaint.Compat;

/// <summary>
/// 表面降级日志（**唯一降频实现**）：同 (reason, content) 5s 窗口内只落一条，其余折叠计数。
/// <para>帧泵与刷新渲染器共用同一闸：两条路径不再各写一份不折叠的同义行。</para>
/// <para>发射键空间 = 受控原因码 × 窗口/材质域，天然有界。</para>
/// </summary>
public static class SurfaceDegradationLog
{
    private const int FoldWindowMs = 5000;

    private static readonly EmissionGate Gate = new();

    /// <summary>实际落盘的降级行数（削减验收用）。</summary>
    public static long EmittedLines => Gate.EmittedLines;

    /// <summary>被 5s 窗口聚合掉的降级行数。</summary>
    public static long FoldedLines => Gate.FoldedLines;

    /// <summary>观测一次降级（不落盘；供需要自选日志端口的调用方使用）。</summary>
    /// <param name="reason">降级原因码。</param>
    /// <param name="content">内容/主体（窗口、宿主 id 等）。</param>
    public static EmissionVerdict Observe(string reason, string content)
    {
        var key = "degraded|" + (string.IsNullOrEmpty(reason) ? "unknown" : reason)
                  + "|" + (content ?? string.Empty);
        return Gate.Observe(key, EmissionPolicy.FoldWindow, FoldWindowMs);
    }

    /// <summary>
    /// 落盘一条降级（经 <see cref="SurfaceCompatLog"/>）：首发写 <c>surface.frame.degraded</c>，
    /// 窗口到期写 <c>surface.frame.degraded.repeat</c> 并带折叠计数。
    /// </summary>
    /// <param name="reason">降级原因码。</param>
    /// <param name="content">内容/主体。</param>
    public static void Write(string reason, string content)
    {
        var verdict = Observe(reason, content);
        if (!verdict.Emit) return;

        if (verdict.First)
        {
            SurfaceCompatLog.Log("surface.frame.degraded", new { reason, content });
            return;
        }

        SurfaceCompatLog.Log("surface.frame.degraded.repeat", new
        {
            reason,
            content,
            count = verdict.Folded + 1,
        });
    }

    /// <summary>清空降频状态（测试/会话重建）。</summary>
    public static void Reset() => Gate.Reset();
}
