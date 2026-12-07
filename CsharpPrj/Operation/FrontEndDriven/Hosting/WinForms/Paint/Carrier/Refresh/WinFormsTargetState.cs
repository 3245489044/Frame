#nullable enable

using System.Windows.Forms;
using Share.SurfacePaint.Hosting;

namespace FrontEndDriven.WinForms.Paint.Carrier.Refresh;

/// <summary>
/// WinForms 载体事实适配器：可见性/客户区/DPI 只在这里从 <see cref="Form"/> 读取。
/// <para>调度器只消费 <see cref="SurfaceTargetState"/>，窗口类型判断不进入核心路径。</para>
/// </summary>
internal static class WinFormsTargetState
{
    /// <summary>载体标识（与 <see cref="FrameDomainKey.CarrierId"/> 同源）。</summary>
    internal const string CarrierId = "winforms";

    /// <summary>读取本拍目标状态（UI 线程调用）。</summary>
    /// <param name="form">窗口根。</param>
    internal static SurfaceTargetState Read(Form form)
    {
        var client = form.ClientSize;
        return new SurfaceTargetState(
            HandleCreated: form.IsHandleCreated,
            Visible: form.Visible,
            Minimized: form.WindowState == FormWindowState.Minimized,
            ClientWidthPx: client.Width,
            ClientHeightPx: client.Height,
            Dpi: form.DeviceDpi,
            Occluded: null,
            CarrierId: CarrierId);
    }

    /// <summary>本窗口的帧域键（窗口差异只体现在这里）。</summary>
    /// <param name="windowId">窗口 id。</param>
    internal static FrameDomainKey DomainOf(string windowId) => new(CarrierId, windowId);

    /// <summary>把载体可见性结论映射为 Share 层中立枚举，避免协议反向依赖 WinForms。</summary>
    internal static SurfaceFrameVisibility ToProtocolVisibility(FrameVisibilityDecision decision)
        => decision switch
        {
            FrameVisibilityDecision.Allow => SurfaceFrameVisibility.Allow,
            FrameVisibilityDecision.Suppress => SurfaceFrameVisibility.Suppressed,
            _ => SurfaceFrameVisibility.EmptyClient,
        };
}
