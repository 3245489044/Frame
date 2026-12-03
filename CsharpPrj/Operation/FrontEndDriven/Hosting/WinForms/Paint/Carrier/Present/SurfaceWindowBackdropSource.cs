#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using Share.SurfacePaint.Hosting.Backdrop;
using SurfacePaint.Contracts;
using UiBackend;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// 窗口级背板来源（静态门面）：只做窗口 → producer 的解析与转发。
/// <para>生产机制（缓存键 / 内容版本 / 分类 / 失败帧 / 退休 / 采样）已在层 2
/// <see cref="BackdropFrameProducer"/>；WinForms 能力（页场解析 / WM_PRINT 控件树 / 重入闸）在
/// <see cref="WinFormsBackdropSource"/>。本类不再持有像素算法。</para>
/// </summary>
internal static class SurfaceWindowBackdropSource
{
    /// <summary>本 producer 能真实产出的来源集合（**唯一能力事实**）。</summary>
    internal static IReadOnlySet<SurfaceBackdropKind> ProducibleSources => BackdropFrameProducer.ProducibleSources;

    private static readonly ConditionalWeakTable<Form, BackdropFrameProducer> States = new();

    /// <summary>当前线程是否处于控件树采集（真重入闸）。</summary>
    internal static bool IsCapturing => BackdropFrameProducer.IsCapturing;

    /// <summary>采集一帧背板（UI 线程；变化驱动，无切片）。缺省来源 = 整窗合成（含非玻璃控件树）。</summary>
    internal static SurfaceTextureFrame CaptureContentLayer(Form form)
        => Drive(form, SurfaceBackdropKind.WindowComposite);

    /// <summary>按声明来源采集一帧背板（页场 / 父面板合成 / 整窗合成）。</summary>
    internal static SurfaceTextureFrame CaptureContentLayer(Form form, SurfaceBackdropKind source)
        => Drive(form, source);

    private static SurfaceTextureFrame Drive(Form form, SurfaceBackdropKind source)
    {
        var producer = ProducerOf(form);
        if (!SurfaceFrameStageAccount.Enabled) return producer.Produce(source, out _, out _);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var frame = producer.Produce(source, out var copyBytes, out var allocBytes);
        var elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000d
                        / System.Diagnostics.Stopwatch.Frequency;
        SurfaceFrameStageAccount.RecordBackdrop(SurfaceAmbient.IdOf(form), elapsedMs, copyBytes, allocBytes);
        return frame;
    }

    private static BackdropFrameProducer ProducerOf(Form form)
        => States.GetValue(form, static f => new BackdropFrameProducer(new WinFormsBackdropSource(f)));

    /// <summary>清空缓存（卸载/测试）：释放缓存位图并重置版本。</summary>
    internal static void Reset()
    {
        foreach (var pair in States)
        {
            pair.Value.Reset();
        }

        States.Clear();
        BackdropFrameProducer.ResetVersion();
    }

    /// <summary>通知「本窗口背后内容变了」（版式/主题/尺寸无关的内容变化）：下一拍重建。</summary>
    internal static void NotifyContentChanged(Form? form)
    {
        if (form is null || form.IsDisposed) return;
        ProducerOf(form).NotifyContentChanged();
    }

    /// <summary>让**所有**窗口的内容版本前移（壁纸/主题切换：玻璃不得继续折射旧背景）。</summary>
    internal static void NotifyAllContentChanged()
    {
        foreach (var pair in States)
        {
            if (pair.Key.IsDisposed) continue;
            pair.Value.NotifyContentChanged();
        }
    }

    /// <summary>上一次背板帧距现在多少毫秒（未产出过 ⇒ -1，不得填 0）。</summary>
    internal static long LastAgeMs(Form? form)
        => form is null || !States.TryGetValue(form, out var producer) ? -1 : producer.LastAgeMs();

    /// <summary>当前**背板事实**（只读投影；不做任何采集推进）。</summary>
    internal static SurfaceTextureFrame Current(Form? form)
        => form is null || !States.TryGetValue(form, out var producer)
            ? SurfaceTextureFrame.Unavailable
            : producer.Current();

    /// <summary>帧的坐标契约（**唯一实现**；换算单源在 <c>SurfaceLocMath</c>）。</summary>
    public static SurfaceCarrierLoc FrameGeometry(Size clientPx, int dpi, Point screenOriginPx)
        => BackdropFrameProducer.FrameGeometry(clientPx, dpi, screenOriginPx);
}
