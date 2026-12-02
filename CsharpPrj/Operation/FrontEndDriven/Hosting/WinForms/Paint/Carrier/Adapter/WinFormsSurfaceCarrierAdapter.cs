#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using Share.SurfacePaint;
using Share.SurfacePaint.Carrier;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using UiBackend;
using WindowKey = Share.SurfacePaint.Carrier.WindowSurfaceKey;

namespace FrontEndDriven.WinForms.Paint.Carrier.Adapter;

/// <summary>
/// WinForms 载体适配器（L5）：只做能力自述、出口落笔、窗口归属与失效。
/// <para>
/// 像素来源有三档且顺序固定：① face 自带像素；② 本窗合成图；③ 目标下方真实采样
/// （<see cref="WinFormsSurfaceBackdropSampler"/>）。任何一档都不可用时显式返回原因码，不伪造像素。
/// </para>
/// <para>
/// 载体物理限制写进能力/原因码而不是注释：<c>BackColor</c> 不接受 alpha（预合成 A=255），
/// 子 HWND 取不到桌面后方内容，round 半径按目标 DPI 换算后以 alpha 遮罩落笔。
/// </para>
/// </summary>
public sealed class WinFormsSurfaceCarrierAdapter : ISurfaceCarrierAdapter
{
    /// <summary>进程级单例（无状态；缓存挂在控件上）。</summary>
    public static readonly WinFormsSurfaceCarrierAdapter Instance = new();

    private static readonly ConditionalWeakTable<Control, AppliedImage> Applied = new();

    /// <inheritdoc />
    public string CarrierId => "winforms";

    /// <inheritdoc />
    public CarrierCapabilitySpec Capabilities { get; } = BuildCapabilities();

    /// <inheritdoc />
    public WindowKey? WindowOf(object target)
    {
        if (target is not Control control || control.IsDisposed) return null;
        var form = control.FindForm();
        if (form is null || form.IsDisposed) return null;

        var dpi = form.DeviceDpi > 0 ? form.DeviceDpi : 96;
        var client = form.ClientSize;
        var quality = SurfacePresentationSettings.FromLegacy().NormalizedQuality;
        var geometry = ((long)client.Width << 32) ^ (uint)client.Height ^ ((long)dpi << 20);
        return new WindowKey(SurfaceAmbient.IdOf(form), dpi, client.Width, client.Height, quality, geometry);
    }

    /// <inheritdoc />
    public bool TryApply(in SurfaceFace face, object target, in SurfacePaintContract contract, out string reason)
    {
        reason = string.Empty;
        if (target is not Control control)
        {
            reason = "target-not-control";
            return false;
        }

        if (control.IsDisposed)
        {
            reason = "target-disposed";
            return false;
        }

        if (contract.Participation is SurfaceParticipation.Inherited or SurfaceParticipation.Platform)
        {
            reason = contract.Participation == SurfaceParticipation.Inherited ? "inherited-no-write" : "platform-no-write";
            return true;
        }

        if (contract.Writer == SurfaceWriterKind.Platform)
        {
            reason = "platform-writer";
            return true;
        }

        return contract.Outlet switch
        {
            SurfaceWriteOutlet.ControlBackColor => ApplyBackColor(control, face, out reason),
            SurfaceWriteOutlet.CompositeSlice or SurfaceWriteOutlet.BitmapFace =>
                ApplyImage(control, face, contract, out reason),
            SurfaceWriteOutlet.CssBackground or SurfaceWriteOutlet.WebViewController =>
                Fail("outlet-not-winforms", out reason),
            _ => Fail("outlet-unregistered", out reason),
        };
    }

    /// <inheritdoc />
    public void Invalidate(object target, SurfaceInvalidationScope scope)
    {
        if (target is not Control control || control.IsDisposed) return;
        if (scope.HasFlag(SurfaceInvalidationScope.Window))
        {
            var form = control.FindForm();
            if (form is not null && !form.IsDisposed) form.Invalidate(invalidateChildren: true);
            return;
        }

        control.Invalidate();
        if (scope.HasFlag(SurfaceInvalidationScope.Geometry)) control.Parent?.Invalidate();
    }

    private static bool ApplyBackColor(Control control, in SurfaceFace face, out string reason)
    {
        reason = string.Empty;
        int argb;
        if (face.Form == SurfaceFaceForm.Solid)
        {
            argb = face.Argb;
            reason = "solid-face";
        }
        else if (face.Pixels is not null)
        {
            using var bitmap = ToBitmap(face);
            if (bitmap is null)
            {
                reason = "pixels-unavailable";
                return false;
            }

            argb = AverageOpaque(bitmap);
            reason = "precomposite-opaque";
        }
        else if (WinFormsSurfaceBackdropSampler.TryAverage(control, out var sampled, out var sampleReason))
        {
            argb = sampled;
            reason = "sampled-parent:" + sampleReason;
        }
        else
        {
            reason = "sample-unavailable:" + sampleReason;
            return false;
        }

        var color = Color.FromArgb(unchecked((int)argb));
        control.BackColor = Color.FromArgb(255, color.R, color.G, color.B);
        if (color.A != 255 && reason.IndexOf("opaque", StringComparison.Ordinal) < 0)
            reason += ":precomposite-opaque";
        return true;
    }

    private static bool ApplyImage(
        Control control, in SurfaceFace face, in SurfacePaintContract contract, out string reason)
    {
        reason = string.Empty;

        Bitmap? bitmap = null;
        var sourceReason = "face-pixels";
        var solid = face.Form == SurfaceFaceForm.Solid;
        if (solid)
        {
            var size = control.ClientSize;
            bitmap = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.FromArgb(unchecked((int)face.Argb)));
            }

            sourceReason = "solid-face";
        }
        else if (face.Pixels is not null)
        {
            bitmap = ToBitmap(face);
        }
        else if (WinFormsSurfaceBackdropSampler.TryCapture(control, out var sampled, out var sampleReason))
        {
            bitmap = sampled;
            sourceReason = "sampled-parent:" + sampleReason;
        }

        if (bitmap is null)
        {
            reason = face.Pixels is null ? "pixels-unavailable" : "bitmap-convert-failed";
            return false;
        }

        try
        {
            // 原生下层控件不在整窗合成图里：采样/切片都要再叠一层真实的下方控件像素。
            // 实心面不叠（它必须完整覆盖背后），否则玻璃会被下层控件穿透成「标签贴纸」。
            if (!solid)
            {
                using var graphics = Graphics.FromImage(bitmap);
                WinFormsSurfaceBackdropSampler.OverlayBelow(control, graphics);
            }

            var dpi = control.DeviceDpi > 0 ? control.DeviceDpi : 96;
            if (contract.CornerRadiusDip > 0f)
            {
                bitmap = ApplyCornerMask(bitmap, contract.CornerRadiusDip, dpi);
            }

            if (face.Window.Dpi > 0 && face.Window.Dpi != dpi)
            {
                sourceReason += ":dpi-mismatch(" + face.Window.Dpi + "->" + dpi + ")";
            }

            control.BackgroundImageLayout = ImageLayout.None;
            control.BackgroundImage = bitmap;
            var cache = Applied.GetValue(control, static _ => new AppliedImage());
            var previous = cache.Image;
            cache.Image = bitmap;
            if (previous is not null && !ReferenceEquals(previous, bitmap)) previous.Dispose();

            reason = sourceReason;
            return true;
        }
        catch (Exception error)
        {
            bitmap.Dispose();
            reason = "apply-failed:" + error.GetType().Name;
            return false;
        }
    }

    private static Bitmap? ToBitmap(in SurfaceFace face)
    {
        if (face.Pixels is not { } pixels) return null;
        var bitmap = SurfaceRasterFrameBitmap.ToBitmap(pixels);

        var source = face.Source;
        if (source.IsEmpty) return bitmap;
        var rect = Rectangle.Intersect(
            new Rectangle(source.X, source.Y, source.Width, source.Height),
            new Rectangle(Point.Empty, bitmap.Size));
        if (rect.Width <= 0 || rect.Height <= 0) return bitmap;
        if (rect == new Rectangle(Point.Empty, bitmap.Size)) return bitmap;

        try
        {
            var cropped = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(cropped))
            {
                graphics.DrawImage(bitmap, new Rectangle(0, 0, rect.Width, rect.Height), rect, GraphicsUnit.Pixel);
            }

            return cropped;
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    /// <summary>按目标 DPI 把 DIP 半径落成 alpha 遮罩（圆角外透明，不参与叠色）。</summary>
    private static Bitmap ApplyCornerMask(Bitmap source, float radiusDip, int dpi)
    {
        using var path = SurfaceGeometry.Shaped(
            new Rectangle(0, 0, source.Width, source.Height), radiusDip, dpi);
        if (path is null) return source;

        var masked = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using (var graphics = Graphics.FromImage(masked))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.SetClip(path, CombineMode.Replace);
                graphics.DrawImageUnscaled(source, 0, 0);
            }

            source.Dispose();
            return masked;
        }
        catch
        {
            masked.Dispose();
            return source;
        }
    }

    private static int AverageOpaque(Bitmap bitmap)
    {
        var stride = Math.Max(1, Math.Min(bitmap.Width, bitmap.Height) / 12);
        long r = 0, g = 0, b = 0, count = 0;
        for (var y = 0; y < bitmap.Height; y += stride)
        {
            for (var x = 0; x < bitmap.Width; x += stride)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.A == 0) continue;
                r += pixel.R;
                g += pixel.G;
                b += pixel.B;
                count++;
            }
        }

        if (count == 0) return Color.FromArgb(255, bitmap.GetPixel(0, 0).R, bitmap.GetPixel(0, 0).G, bitmap.GetPixel(0, 0).B).ToArgb();
        return Color.FromArgb(255, (int)(r / count), (int)(g / count), (int)(b / count)).ToArgb();
    }

    private static bool Fail(string code, out string reason)
    {
        reason = code;
        return false;
    }

    private static CarrierCapabilitySpec BuildCapabilities()
    {
        var outlets = new Dictionary<SurfaceWriteOutlet, OutletCap>
        {
            [SurfaceWriteOutlet.CompositeSlice] = new(true, "background-image-alpha"),
            [SurfaceWriteOutlet.BitmapFace] = new(true, "background-image-alpha"),
            [SurfaceWriteOutlet.ControlBackColor] = OutletCap.OpaqueOnly("winforms-backcolor-no-alpha"),
            [SurfaceWriteOutlet.Platform] = new(false, "no-write"),
        };

        var primitives = new Dictionary<SurfacePrimitive, PrimitiveCap>
        {
            [SurfacePrimitive.Backdrop] = new(SurfacePrimitive.Backdrop, UiCapabilityLevel.Emulated, false, "parent-sample-no-desktop"),
            [SurfacePrimitive.Fill] = new(SurfacePrimitive.Fill, UiCapabilityLevel.Supported, true, "gdi-fill"),
            [SurfacePrimitive.Gradient] = new(SurfacePrimitive.Gradient, UiCapabilityLevel.Supported, true, "gdi-gradient"),
            [SurfacePrimitive.Texture] = new(SurfacePrimitive.Texture, UiCapabilityLevel.Supported, true, "gdi-image"),
            [SurfacePrimitive.Stroke] = new(SurfacePrimitive.Stroke, UiCapabilityLevel.Supported, true, "gdi-stroke"),
            [SurfacePrimitive.InnerShadow] = new(SurfacePrimitive.InnerShadow, UiCapabilityLevel.Emulated, true, "gdi-approx"),
            [SurfacePrimitive.Specular] = new(SurfacePrimitive.Specular, UiCapabilityLevel.Emulated, true, "gdi-sheen"),
        };

        var kinds = new HashSet<UiBackdropKind>
        {
            UiBackdropKind.None,
            UiBackdropKind.PageField,
            UiBackdropKind.ParentSnapshot,
            UiBackdropKind.ParentComposite,
            UiBackdropKind.WindowComposite,
        };

        return new CarrierCapabilitySpec(
            "winforms",
            SurfaceCompositionMode.None,
            SurfaceAlphaMode.Ignore,
            SupportsOwnerDraw: true,
            SupportsGpuComposition: false,
            SupportsDesktopBackdrop: false,
            outlets,
            primitives,
            kinds);
    }

    private sealed class AppliedImage
    {
        internal Bitmap? Image;
    }
}
