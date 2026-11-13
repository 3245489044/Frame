#nullable enable

using System.Drawing;
using FrontEndDriven.WinForms.Paint.Ports;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;
using MathematicalAlgorithms.Surface;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Ambient;
using Share.SurfacePaint.Hosting;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Foundation;

/// <summary>
/// 页面装饰层（WinForms 兼容门面）：实现单源 = <see cref="SurfaceAmbientScene"/>（Share.SurfacePaint）。
/// <para>2026-11-08：光栅/缓存/光解算已下沉；本类只把 Control 坐标换算成 <see cref="SurfaceViewport"/>。</para>
/// </summary>
internal static class SurfaceAmbient
{
    /// <summary>装饰层是否可用。</summary>
    internal static bool Enabled => SurfaceAmbientScene.Enabled;

    /// <summary>最近一次解算的光态（只读观测；null = 尚未解算）。</summary>
    internal static SurfaceLightState? LastState => SurfaceAmbientScene.LastState;

    /// <summary>安装期写入口。</summary>
    internal static void Configure(SurfaceAmbientTokens tokens) => SurfaceAmbientScene.Configure(tokens);

    /// <summary>卸载。</summary>
    internal static void Reset() => SurfaceAmbientScene.Reset();

    /// <summary>释放某控件的 chrome 缓存。</summary>
    internal static void Release(Control? control)
        => SurfaceAmbientScene.Release(control is null ? null : IdOf(control));

    /// <summary>宿主背景（页面场切片）。B4 后仅测试/诊断调用；生产像素来自快照。</summary>
    internal static void PaintHostSurface(Control control, Graphics graphics)
        => SurfaceAmbientScene.PaintHostSurface(
            ViewportOf(control), IdOf(control), graphics, WinFormsSurfacePorts.Engine ?? WinFormsSurfaceEnginePort.Instance, WinFormsSurfacePorts.Log);

    /// <summary>卡片 chrome。B4 后仅测试/诊断调用；生产像素来自快照。</summary>
    internal static void PaintPanelChrome(Control control, Graphics graphics, Rectangle bounds, ResolvedMaterial material)
        => SurfaceAmbientScene.PaintPanelChrome(IdOf(control), ViewportOf(control), graphics, bounds, material);

    /// <summary>
    /// 控件 → 视口（宿主内偏移 + 控件/宿主双 DPI 的 <see cref="SurfaceViewport"/>）。
    /// <para>三个入口分工（不再有「唯一入口」的单点声明）：① 视口 = 本方法（控件尺寸 + 偏移）；
    /// ② 屏幕客户区 DIP 载体帧 = <see cref="SurfaceLightCarrierOrigin.Of"/>（锚点发布用）；
    /// ③ 卡矩形 → 窗体客户区像素 = <c>SkinDecorator.SpaceOf</c> 的 <c>SurfaceRectSpace</c>。
    /// 三者共用同一算术单源 <see cref="SurfaceLocMath"/>，各自只取不同的 Control 实测值。</para>
    /// </summary>
    internal static SurfaceViewport ViewportOf(Control control)
    {
        var form = control.FindForm() ?? control;
        var formDpi = BorderUnits.NormalizeDpi(form.DeviceDpi);
        var dpi = BorderUnits.NormalizeDpi(control.DeviceDpi);
        var origin = control.PointToScreen(Point.Empty);
        var formOrigin = form.PointToScreen(Point.Empty);
        var scale = BorderUnits.BaseDpi / dpi;
        var formScale = BorderUnits.BaseDpi / formDpi;
        var loc = SurfaceLocMath.ViewportOf(
            control.ClientSize.Width, control.ClientSize.Height, dpi,
            form.ClientSize.Width, form.ClientSize.Height, formDpi,
            origin.X - formOrigin.X, origin.Y - formOrigin.Y,
            formOrigin.X, formOrigin.Y, origin.X, origin.Y,
            scale, formScale);
        return new SurfaceViewport(
            loc.Width, loc.Height, loc.Dpi,
            loc.HostWidth, loc.HostHeight, loc.HostDpi,
            loc.OffsetX, loc.OffsetY,
            loc.HostOriginXDip, loc.HostOriginYDip,
            loc.OriginXDip, loc.OriginYDip);
    }

    /// <summary>
    /// 控件稳定标识（缓存/诊断键，**唯一实现**）：实例序号 + 名称。
    /// <para>用实例序号而不是 <see cref="object.GetHashCode"/>：哈希可碰撞且不可读，
    /// 会让卡片键/诊断键错配（原先 LightSource 另有一套不含序号的命名）。</para>
    /// </summary>
    internal static string IdOf(Control control)
        // 名称在**首次取号时冻结**：控件可能在 Attach 之后才被赋 Name（原先每次现读 Name，
        // 同一实例会先报 ":Panel" 再报 ":MainView"，会话缓存的 hostId 与快照卡片键因此永久错配）。
        => Ids.GetValue(control, static c => new IdBox(
            Interlocked.Increment(ref _idSeed),
            string.IsNullOrWhiteSpace(c.Name) ? c.GetType().Name : c.Name)).Text;

    private static readonly ConditionalWeakTable<Control, IdBox> Ids = new();
    private static int _idSeed;

    private sealed class IdBox
    {
        internal IdBox(int serial, string name)
            => Text = "winforms:" + serial.ToString("X8", CultureInfo.InvariantCulture) + ":" + name;

        /// <summary>稳定标识（构造后不变；同一个控件在整个生命周期内恒为同一个串）。</summary>
        internal string Text { get; }
    }
}
