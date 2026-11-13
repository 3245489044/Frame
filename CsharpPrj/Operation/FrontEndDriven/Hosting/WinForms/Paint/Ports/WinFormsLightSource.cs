#nullable enable

using System;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using System.Windows.Forms;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Hosting;
using SurfacePaint.Contracts;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Ports;

/// <summary>
/// WinForms 运行时光来源（<see cref="ISurfaceLightSource"/> 唯一实现）：
/// 只从全局光场 <see cref="SurfaceLightRegistry.Current"/> 采样；没有帧 ⇒ null（载体保持声明值）。
/// </summary>
internal sealed class WinFormsLightSource : ISurfaceLightSource
{
    private readonly Control _control;
    private bool _fallbackLogged;

    internal WinFormsLightSource(Control control) => _control = control;

    /// <summary>
    /// 测试/诊断用可控光源（null ⇒ 按光场解析）。只替换动态光解析，不改变静态底光的分钟量化。
    /// </summary>
    internal static Func<Control, SurfaceLightState?>? Override { get; set; }

    /// <inheritdoc />
    public SurfaceLightState? Resolve(SurfaceViewport viewport)
    {
        if (Override is { } over) return over(_control);

        SurfaceLightPump.EnsureStarted(_control);
        var current = SurfaceLightRegistry.Current;
        if (current is null)
        {
            if (!_fallbackLogged)
            {
                _fallbackLogged = true;
                SkinDiagnostics.RecordLightDegraded(
                    SkinDiagnostics.LightDegradedStages.Pump,
                    "engine-frame-unavailable", "SurfaceLightRegistry.Current=null");
            }

            return null;
        }

        var carrier = SurfaceLightCarrierOrigin.Of(_control);
        var coverage = new SurfaceLightCoverage(
            carrier.ScreenXDip, carrier.ScreenYDip, carrier.WidthDip, carrier.HeightDip);
        var state = SurfaceLightPointer.Apply(
            current, coverage, carrier.Dpi,
            SurfacePointerState.Unavailable, carrier.WidthDip, carrier.HeightDip);
        if (state is not { HasValue: true }) return null;

        // 探针口径可见化：本探针用 SurfacePointerState.Unavailable 采样，样本里**没有**指针成员，
        // 只有环境光锚点。把来源写清楚，避免「探针没看到光标光」被读成「光源没亮」。
        var pointerEmitters = 0;
        if (state.Value.Emitters is { Count: > 0 } emitters)
        {
            for (var i = 0; i < emitters.Count; i++)
            {
                if (emitters[i].Kind == SurfaceLightEmitterKind.Pointer && emitters[i].Weight > 0f) pointerEmitters++;
            }
        }

        SkinDiagnostics.RecordLightProbe(
            CarrierId(),
            pointerEmitters > 0 ? "ambient+pointer" : "ambient-anchor",
            pointerEmitters,
            state.Value.PointerWeight,
            FormattableString.Invariant($"({current.AnchorX:F1},{current.AnchorY:F1})"));
        return state;
    }

    private string CarrierId() => SurfaceAmbient.IdOf(_control);
}
