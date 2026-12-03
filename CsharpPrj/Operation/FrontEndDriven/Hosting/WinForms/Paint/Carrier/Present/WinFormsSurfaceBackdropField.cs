#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Card.Surface.Contract.Scene;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Scene;
using Share.SurfacePaint.Carrier;
using Share.SurfacePaint.Hosting.Backdrop;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Present;

/// <summary>
/// WinForms 背板场实现：把「声明来源」落到现有的窗口级 producer（<see cref="SurfaceWindowBackdropSource"/>），
/// 再按取样矩形裁出 <see cref="SurfaceBackdropSample"/>。
/// <para>职责边界：本类只做「来源裁决 → 窗口场 → 矩形裁片」；不重建模糊/合成/绘制契约，
/// 也不在控件侧自行拍截图。控件树来源由 producer 统一按声明落笔（排除玻璃面及其子树）。</para>
/// </summary>
internal sealed class WinFormsSurfaceBackdropField : ISurfaceBackdropField
{
    private readonly Form _form;

    /// <summary>创建绑定到指定窗口的背板场。</summary>
    /// <param name="form">窗口根（必须与 <see cref="WindowSurfaceKey.WindowId"/> 指向同一窗口）。</param>
    /// <param name="declaredSource">声明来源：页场 / 父面板合成 / 整窗合成。</param>
    internal WinFormsSurfaceBackdropField(
        Form form, SurfaceBackdropKind declaredSource = SurfaceBackdropKind.WindowComposite)
    {
        _form = form ?? throw new ArgumentNullException(nameof(form));
        // 可产来源是单一事实：本类只接受 producer 真能产出的来源，不在这里另写一份白名单。
        if (!SurfaceWindowBackdropSource.ProducibleSources.Contains(declaredSource))
        {
            throw new ArgumentOutOfRangeException(
                nameof(declaredSource), declaredSource, "背板场只接受页场/父面板合成/整窗合成。");
        }

        DeclaredSource = declaredSource;
    }

    /// <summary>声明来源（背板/页场来源的声明面）。</summary>
    internal SurfaceBackdropKind DeclaredSource { get; }

    /// <summary>
    /// 取整窗内容层帧（供采集路径注入使用，不再由调用点直接碰 producer）。
    /// <para>与 <see cref="TryCapture"/> 共用同一条 producer/来源裁决；返回值可为显式 Unavailable。</para>
    /// </summary>
    internal SurfaceTextureFrame CaptureWindowFrame()
        => SurfaceWindowBackdropSource.CaptureContentLayer(_form, DeclaredSource);

    /// <inheritdoc />
    public bool TryCapture(
        in WindowSurfaceKey window,
        in SurfaceRectDip region,
        in SurfaceBackdropDemand demand,
        out SurfaceBackdropSample sample,
        out string reason)
    {
        sample = default;
        reason = string.Empty;

        if (!window.IsValid)
        {
            reason = "backdrop-window-key-invalid";
            return false;
        }

        if (_form.IsDisposed || !_form.IsHandleCreated)
        {
            reason = "backdrop-window-not-ready";
            return false;
        }

        // 采集固定用构造时的 _form：键必须指向同一窗口，否则会把本窗口像素打上别的窗口键。
        if (!string.Equals(window.WindowId, SurfaceAmbient.IdOf(_form), StringComparison.Ordinal))
        {
            reason = "backdrop-window-mismatch";
            return false;
        }

        // 客户区尺寸是键的一部分；与当前窗口不符说明键已陈旧，样本不能冒充本帧。
        var client = _form.ClientSize;
        if (window.WidthPx != client.Width || window.HeightPx != client.Height)
        {
            reason = "backdrop-window-geometry-stale";
            return false;
        }

        if (region.IsEmpty)
        {
            reason = "backdrop-region-empty";
            return false;
        }

        var effectiveDemand = demand;
        if (effectiveDemand == default)
        {
            effectiveDemand = SurfaceBackdropDemand.Default;
        }

        // 来源选择只有一处：规则表在 producer 可产集合内回退，这里不再二次拒绝
        //（第二份「引擎纹理/桌面不支持」白名单会让规则层与适配层给出不同答案）。
        if (!SurfaceBackdropFieldRules.TryChoose(
                DeclaredSource, effectiveDemand, out var kind, out reason,
                SurfaceWindowBackdropSource.ProducibleSources))
        {
            return false;
        }

        var frame = SurfaceWindowBackdropSource.CaptureContentLayer(_form, kind);
        if (!frame.Available || frame.Content is not Bitmap bitmap)
        {
            // Flat 但无载荷 = 供给缺陷，不得折叠成普通 backdrop-unavailable：
            // 载体必须能区分「背板平坦」与「背板缺席」，否则光学层无法给出正确降级。
            reason = frame.ContentState == SurfaceBackdropContent.Flat
                ? "backdrop-flat-no-payload"
                : string.IsNullOrEmpty(frame.Reason) ? "backdrop-unavailable" : frame.Reason;
            return false;
        }

        var dpi = frame.Dpi > 0 ? frame.Dpi : window.Dpi > 0 ? window.Dpi : 96;
        var scaleX = frame.Coverage.Width > 0f ? bitmap.Width / frame.Coverage.Width : 1f;
        var scaleY = frame.Coverage.Height > 0f ? bitmap.Height / frame.Coverage.Height : 1f;

        var left = ToPixel(region.X - frame.OriginX, scaleX);
        var top = ToPixel(region.Y - frame.OriginY, scaleY);
        var right = ToPixel(region.Right - frame.OriginX, scaleX);
        var bottom = ToPixel(region.Bottom - frame.OriginY, scaleY);

        left = Math.Clamp(left, 0, bitmap.Width);
        top = Math.Clamp(top, 0, bitmap.Height);
        right = Math.Clamp(right, 0, bitmap.Width);
        bottom = Math.Clamp(bottom, 0, bitmap.Height);

        var width = right - left;
        var height = bottom - top;
        if (width <= 0 || height <= 0)
        {
            reason = "backdrop-region-empty";
            return false;
        }

        Bitmap? crop = null;
        try
        {
            crop = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(crop))
            {
                graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                graphics.DrawImage(
                    bitmap,
                    new Rectangle(0, 0, width, height),
                    new Rectangle(left, top, width, height),
                    GraphicsUnit.Pixel);
            }

            var pixels = SurfaceRasterFrames.FromBitmap(crop, out var rasterCode);
            if (pixels is null)
            {
                reason = string.IsNullOrEmpty(rasterCode) ? "backdrop-raster-failed" : rasterCode;
                return false;
            }

            var originX = frame.OriginX + (scaleX > 0f ? left / scaleX : 0f);
            var originY = frame.OriginY + (scaleY > 0f ? top / scaleY : 0f);
            sample = new SurfaceBackdropSample(
                kind,
                frame.Version,
                frame.ContentState,
                pixels,
                originX,
                originY,
                dpi,
                string.Empty);
            return true;
        }
        finally
        {
            crop?.Dispose();
        }
    }

    private static int ToPixel(float dip, float scale)
        => (int)Math.Round(dip * scale, MidpointRounding.AwayFromZero);
}

/// <summary>
/// 背板场的窗口级注入点：采集路径只问「这个窗口的场是谁」，不再直接调用 producer。
/// <para>默认按窗口惰性创建 <see cref="WinFormsSurfaceBackdropField"/>；宿主可先注册自定义场覆盖默认。</para>
/// </summary>
internal static class SurfaceBackdropFieldHost
{
    private static readonly ConditionalWeakTable<Form, WinFormsSurfaceBackdropField> Fields = new();

    /// <summary>注册（或替换）窗口的背板场。</summary>
    internal static void Bind(Form form, WinFormsSurfaceBackdropField field)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(field);
        Fields.AddOrUpdate(form, field);
    }

    /// <summary>取窗口的背板场（缺省惰性创建）。</summary>
    internal static WinFormsSurfaceBackdropField For(Form form)
        => Fields.GetValue(form, static f => new WinFormsSurfaceBackdropField(f));
}
