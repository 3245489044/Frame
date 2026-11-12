#nullable enable

using System;
using Modules.Frameworks.LayoutKernel.Abstractions;

namespace FrontEndDriven.ControlRender.Layout.Hosting;

/// <summary>
/// WinForms 兜底扫描节拍：随消息泵在 UI 线程触发。
/// <para>只有生产装配路径创建并启动；测试态不建定时器（保持订阅/调度接线纯同步）。</para>
/// </summary>
internal sealed class WinFormsLayoutTickSource : ILayoutTickSource
{
    private System.Windows.Forms.Timer? _timer;

    public void Start(int intervalMs, Action tick)
    {
        ArgumentNullException.ThrowIfNull(tick);

        Stop();

        var timer = new System.Windows.Forms.Timer { Interval = intervalMs };
        timer.Tick += (_, _) => tick();
        timer.Start();
        _timer = timer;
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer?.Dispose();
        _timer = null;
    }
}
