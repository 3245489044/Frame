#nullable enable

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Card.Surface.Contract.Scene;
using FrontEndDriven.WinForms.Paint.Carrier.Scene;
using Share.SurfacePaint.Hosting.Backdrop;
using UiBackend;
using SurfaceBackdropDemand = Share.SurfacePaint.Hosting.Backdrop.SurfaceBackdropDemand;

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
        if (declaredSource is not SurfaceBackdropKind.PageField
            and not SurfaceBackdropKind.ParentComposite
            and not SurfaceBackdropKind.WindowComposite)
        {
            throw new ArgumentOutOfRangeException(
                nameof(declaredSource), declaredSource, "背板场只接受页场/父面板合成/整窗合成。");
        }

        DeclaredSource = declaredSource;
    }

    /// <summary>声明来源（背板/页场来源的声明面）。</summary>
    internal SurfaceBackdropKind DeclaredSource { get; }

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

        if (!SurfaceBackdropFieldRules.TryChoose(
                DeclaredSource, effectiveDemand, out var kind, out reason))
        {
            return false;
        }

        // 本 producer 只实现页场/父面板/整窗三种真实像素来源；引擎纹理/桌面不由 WinForms 窗口场伪造。
        if (kind is not SurfaceBackdropKind.PageField
            and not SurfaceBackdropKind.ParentComposite
            and not SurfaceBackdropKind.WindowComposite)
        {
            reason = "backdrop-source-unsupported";
            return false;
        }

        var frame = SurfaceWindowBackdropSource.CaptureContentLayer(_form, kind);
        if (!frame.Available || frame.Content is not Bitmap bitmap)
        {
            reason = string.IsNullOrEmpty(frame.Reason)
                ? "backdrop-unavailable"
                : frame.Reason;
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
