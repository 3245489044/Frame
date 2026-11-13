#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using ContractFramework.Runtime;
using Share.SurfacePaint.Hosting;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// 整窗上屏阶段（**窗口像素唯一上屏点**）：一次合成 + 一次贴图，与控件数无关。
/// <para>仅在构造期选择整窗合成（<see cref="SurfaceCompositionOptions.ComposedPresent"/>）的宿主上挂载；
/// 默认路径仍由各控件 <see cref="SkinDecorator"/> 自绘贴图，两路径不共存于同一窗口。</para>
/// <para>层级：窗体自身 Paint 先于子控件，故合成层在底；原生控件（属性通道）仍自绘于其上，与现状一致。</para>
/// </summary>
internal static class SurfacePresentHost
{
    private static readonly Dictionary<Form, Hook> Hooks = new();

    private static long _presents;
    private static long _emptyPresents;
    private static long _capturedSkips;

    /// <summary>上屏次数（判据 S1：每窗口每帧恰 +1，与控件数无关）。</summary>
    internal static long PresentCount => Interlocked.Read(ref _presents);

    /// <summary>无快照时跳过的上屏次数（诊断；稳态应只在首帧前出现）。</summary>
    internal static long EmptyPresents => Interlocked.Read(ref _emptyPresents);

    /// <summary>背板采集期跳过次数（防止 WM_PRINT 重入）。</summary>
    internal static long CaptureSkips => Interlocked.Read(ref _capturedSkips);

    /// <summary>挂载整窗上屏（同一窗体幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Attach(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (Hooks.ContainsKey(form)) return;

        var hook = new Hook();
        hook.Handler = (_, e) => Present(form, e);
        form.Paint += hook.Handler;
        form.Disposed += (_, _) => Detach(form);
        Hooks.Add(form, hook);
    }

    /// <summary>摘除整窗上屏（幂等）。</summary>
    /// <param name="form">窗口根。</param>
    internal static void Detach(Form form)
    {
        if (!Hooks.TryGetValue(form, out var hook)) return;
        if (hook.Handler is not null && !form.IsDisposed) form.Paint -= hook.Handler;
        hook.Handler = null;
        Hooks.Remove(form);
    }

    /// <summary>窗体当前是否挂着整窗上屏。</summary>
    internal static bool IsAttached(Form? form) => form is not null && Hooks.ContainsKey(form);

    private static void Present(Form form, PaintEventArgs e)
    {
        // 窗口级背板采集会以 WM_PRINT 重入；此时留空（父级背景即「背后」），防递归。
        if (SurfaceWindowBackdropSource.IsCapturing)
        {
            Interlocked.Increment(ref _capturedSkips);
            return;
        }

        // 四态查找（D1）：NoHost 是「接线缺失」，与「首帧未产出」的处置不同，不得压平成一个空快照。
        var lookup = SurfaceRefreshHost.LookupSnapshot(form);
        if (lookup.Kind == SurfaceRefreshHost.SurfaceSnapshotKind.NoHost)
        {
            ReportNoHostOnce(form);
            Interlocked.Increment(ref _emptyPresents);
            return;
        }

        var snapshot = lookup.Snapshot;
        if (snapshot is null || !snapshot.HasContent)
        {
            Interlocked.Increment(ref _emptyPresents);
            return;
        }

        var client = form.ClientSize;
        if (client.Width <= 0 || client.Height <= 0) return;

        var target = SurfaceWindowComposition.Rent(client);
        SurfaceWindowComposition.Compose(snapshot, SkinDecorator.ComposedCardsOf(form), target);

        // 上屏：整窗一次贴图（唯一落笔点）。
        e.Graphics.DrawImageUnscaled(target, 0, 0);
        Interlocked.Increment(ref _presents);

        SurfaceRefreshHost.ReleaseConsumed(form, snapshot);
    }

    /// <summary>
    /// 整窗上屏已挂载却查不到宿主 ⇒ 本窗口永远不会产出帧：同一窗口只发一次判据事实（不逐帧刷）。
    /// <para>这正是 D1 要保留的区分：旧 <c>?? Empty</c> 把它记成「首帧前的空上屏」，接线缺失因此永久不可见。</para>
    /// </summary>
    private static void ReportNoHostOnce(Form form)
    {
        if (!Hooks.TryGetValue(form, out var hook) || hook.NoHostReported) return;
        hook.NoHostReported = true;
        JudgmentHub.Publish(JudgmentFact.Fail(
            "surface",
            "present-host",
            "surface-present-no-host",
            "整窗上屏已挂载，但该窗口没有 SurfaceRefreshHost（未 EnsureFor 或已释放）：本窗口不会产出任何帧"));
    }

    private sealed class Hook
    {
        internal PaintEventHandler? Handler { get; set; }

        /// <summary>NoHost 事实是否已上报（每窗口一次）。</summary>
        internal bool NoHostReported { get; set; }
    }
}
