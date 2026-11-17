#nullable enable

using System;
using System.Windows.Forms;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// 光场通道·UI 侧外壳：**只登记锚点事实与读快照**，采样/发布全部在
/// <see cref="SurfaceLightClock"/>（后台单钟）。
/// <para>为什么保留本类：锚点（DPI / 虚拟屏矩形）是 UI 线程事实，必须在含消息循环的线程读取；
/// 钟只接受不可变事实。旧实现把采样与发布也留在这里，于是 1Hz 采样直接压住消息循环（E-05）。</para>
/// <para>进程内光定时器恰一个（在钟内）；本类不再构造任何 Timer。</para>
/// </summary>
internal static class SurfaceLightPump
{
    /// <summary>节拍周期（与钟同源，禁第二份常量）。</summary>
    internal const int IntervalMs = SurfaceLightClock.IntervalMs;

    /// <summary>光泵可判定状态：是否起表、在哪个线程起表、tick/发布计数与最近判定原因。</summary>
    internal readonly record struct SurfaceLightPumpStatus(
        bool Started,
        int UiThreadId,
        long Ticks,
        long Published,
        string LastReason,
        long LastPublishTick);

    /// <summary>光泵状态快照（诊断/测试；无帧时用 <see cref="SurfaceLightPumpStatus.LastReason"/> 判定原因）。</summary>
    internal static SurfaceLightPumpStatus Status
    {
        get
        {
            var clock = SurfaceLightClock.Snapshot;
            return new SurfaceLightPumpStatus(
                clock.Started,
                clock.UiThreadId,
                clock.Ticks,
                clock.Published,
                clock.LastReason,
                clock.LastPublishTick);
        }
    }

    /// <summary>引擎光 look 子集（装配期由生效快照登记；空 ⇒ 引擎按覆盖区派生）。</summary>
    public static SurfaceLightLook Look
    {
        get => SurfaceLightClock.Look;
        set => SurfaceLightClock.Look = value;
    }

    /// <summary>
    /// 首次需要光时登记锚点（必须在含消息循环的 UI 线程调用）；已起表且事实未变 ⇒ 零写入。
    /// <para>锚点窗口销毁后再调用即**换锚**：节拍沿用，只换 DPI/虚拟屏事实。</para>
    /// </summary>
    /// <param name="anchor">锚点控件（存活探针 + DPI 来源）。</param>
    public static void EnsureStarted(Control anchor)
    {
        // 死锚点不接受：否则「启动」等于把一个必然 anchor-missing 的钟固定下来。
        if (anchor.IsDisposed) return;

        var screen = SystemInformation.VirtualScreen;
        SurfaceLightClock.EnsureStarted(new SurfaceLightClock.SurfaceLightAnchorFacts(
            anchor.DeviceDpi > 0 ? anchor.DeviceDpi : 96,
            screen.X, screen.Y, screen.Width, screen.Height));
    }

    /// <summary>测试隔离用：放弃当前表并清空锚点/计数（生产路径不调用）。</summary>
    internal static void ResetForTests() => SurfaceLightClock.ResetForTests();

    /// <summary>测试/诊断用：手工推进一拍（与后台钟同一采样体）。</summary>
    internal static void PullOnce() => SurfaceLightClock.PullOnce();

    /// <summary>屏幕覆盖区（屏幕 DIP）；与钟内采样同一换算口径。</summary>
    /// <param name="anchor">锚点控件（DPI 来源）。</param>
    internal static SurfaceLightCoverage ScreenCoverage(Control anchor)
        => SurfaceLightClock.ScreenCoverage(anchor.DeviceDpi > 0 ? anchor.DeviceDpi : 96);
}
