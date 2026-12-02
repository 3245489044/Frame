#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Card.Contract.Plan;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using Share.SurfacePaint;
using Share.SurfacePaint.Carrier;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Hosting;
using UiBackend;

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

    /// <summary>WinForms 窗口键命名空间前缀（与 <c>SurfaceAmbient.IdOf</c> 的产出同形；仅用于区分本仓键与离屏/测试键）。</summary>
    private const string WinFormsWindowIdPrefix = "winforms:";

    /// <inheritdoc />
    public string CarrierId => "winforms";

    /// <inheritdoc />
    public CarrierCapabilitySpec Capabilities { get; } = BuildCapabilities();

    /// <inheritdoc />
    public WindowSurfaceKey? WindowOf(object target)
    {
        if (target is not Control control || control.IsDisposed) return null;
        var form = control.FindForm();
        if (form is null || form.IsDisposed) return null;

        var dpi = form.DeviceDpi > 0 ? form.DeviceDpi : 96;
        var client = form.ClientSize;
        var quality = SurfacePresentationSettings.FromLegacy().NormalizedQuality;
        var geometry = ((long)client.Width << 32) ^ (uint)client.Height ^ ((long)dpi << 20);
        return new WindowSurfaceKey(SurfaceAmbient.IdOf(form), dpi, client.Width, client.Height, quality, geometry);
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

        // 无写入的分支必须返回 false：true 在调用方语义里是「已落笔」，据此更新缓存/失效会失真。
        if (contract.Participation is SurfaceParticipation.Inherited or SurfaceParticipation.Platform)
        {
            reason = contract.Participation == SurfaceParticipation.Inherited ? "inherited-no-write" : "platform-no-write";
            return false;
        }

        if (contract.Writer == SurfaceWriterKind.Platform)
        {
            reason = "platform-writer-no-write";
            return false;
        }

        // Writer ↔ Outlet 约束（见 SurfaceWriterKind 契约）：Composer 的控件不得再写 BackColor，
        // Property 的控件不得再贴切片/位图面。声明面已存在，执行面必须在此拒掉，否则像素所有权被旁路。
        if (contract.Writer == SurfaceWriterKind.Composer && contract.Outlet == UiWriteOutlet.ControlBackColor)
        {
            reason = "composer-no-backcolor";
            return false;
        }

        if (contract.Writer == SurfaceWriterKind.Property
            && contract.Outlet is UiWriteOutlet.CompositeSlice or UiWriteOutlet.BitmapFace)
        {
            reason = "property-no-image";
            return false;
        }

        return contract.Outlet switch
        {
            UiWriteOutlet.ControlBackColor => ApplyBackColor(control, face, contract, out reason),
            UiWriteOutlet.CompositeSlice or UiWriteOutlet.BitmapFace =>
                ApplyImage(control, face, contract, out reason),
            UiWriteOutlet.CssBackground or UiWriteOutlet.WebViewController =>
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

    private static bool ApplyBackColor(
        Control control, in SurfaceFace face, in SurfacePaintContract contract, out string reason)
    {
        reason = string.Empty;

        // 跨窗/DPI 守卫：与 ApplyImage 同一判据。BackColor 不承载几何，但承载颜色语义；
        // 把其他窗口/旧 DPI 的面平均进来会写出错误底色且原因码看不出面已失效。实心面不含几何，不参与校验。
        if (face.Form != SurfaceFaceForm.Solid && !MatchesWindow(control, face, out var windowReason))
        {
            reason = windowReason;
            return false;
        }

        // 属性出口只有不透明 BackColor 一条像素通道，无法兑现圆角；静默画直角会丢掉声明，
        // 故显式拒绝（fail-closed），由调用方改走可承载圆角的位图出口。
        if (contract.CornerRadiusDip > 0f)
        {
            reason = "backcolor-no-corner-radius";
            return false;
        }

        int argb;
        if (face.Form == SurfaceFaceForm.Solid)
        {
            argb = face.Argb;
            reason = "solid-face";
        }
        else if (face.Pixels is not null)
        {
            using var bitmap = ToBitmap(face, out var pixelsReason);
            if (bitmap is null)
            {
                reason = pixelsReason;
                return false;
            }

            if (!WinFormsSurfaceBackdropSampler.TryAverage(bitmap, out argb, out var averageReason))
            {
                reason = averageReason;
                return false;
            }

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

        var color = Color.FromArgb(unchecked(argb));
        WriteOpaqueBackColor(control, argb);
        if (color.A != 255 && reason.IndexOf("opaque", StringComparison.Ordinal) < 0)
            reason += ":precomposite-opaque";
        return true;
    }

    /// <summary>
    /// 属性出口的落笔（供属性投影器调用）：像素值由调用方解析，适配器只负责出口纪律与写入。
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="argb">已解析像素色（alpha 会被压成 A=255）。</param>
    /// <param name="contract">绘制契约（圆角等不可兑现项在此 fail-closed）。</param>
    /// <param name="reason">结果原因码。</param>
    internal bool TryApplyBackColor(
        Control control, int argb, in SurfacePaintContract contract, out string reason)
    {
        reason = string.Empty;
        if (control is null || control.IsDisposed)
        {
            reason = "target-disposed";
            return false;
        }

        if (contract.Outlet != UiWriteOutlet.ControlBackColor)
        {
            reason = "outlet-mismatch";
            return false;
        }

        if (contract.CornerRadiusDip > 0f)
        {
            reason = "backcolor-no-corner-radius";
            return false;
        }

        var color = Color.FromArgb(unchecked(argb));
        WriteOpaqueBackColor(control, argb);
        reason = color.A == 255 ? "solid-face" : "precomposite-opaque";
        return true;
    }

    /// <summary>BackColor 结构上不接受 alpha：统一在此压成 A=255（唯一写点）。</summary>
    private static void WriteOpaqueBackColor(Control control, int argb)
    {
        var color = Color.FromArgb(unchecked(argb));
        control.BackColor = Color.FromArgb(255, color.R, color.G, color.B);
    }

    private static bool ApplyImage(
        Control control, in SurfaceFace face, in SurfacePaintContract contract, out string reason)
    {
        reason = string.Empty;

        // 跨窗/DPI 守卫：face 的窗口作用域与目标窗口不一致时拒绝落笔（fail-closed），
        // 不再把旧 DPI/旧尺寸的像素贴上去并报告成功。实心面不含几何，不参与该判据。
        if (face.Form != SurfaceFaceForm.Solid && !MatchesWindow(control, face, out var windowReason))
        {
            reason = windowReason;
            return false;
        }

        Bitmap? bitmap = null;
        var sourceReason = "face-pixels";
        var solid = face.Form == SurfaceFaceForm.Solid;
        var pixelsProvided = false;
        if (solid)
        {
            var size = control.ClientSize;
            bitmap = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.FromArgb(unchecked(face.Argb)));
            }

            sourceReason = "solid-face";
        }
        else if (face.Pixels is not null)
        {
            pixelsProvided = true;
            bitmap = ToBitmap(face, out var pixelsReason);
            if (bitmap is null)
            {
                reason = pixelsReason;
                return false;
            }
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
            // Source 已在 ToBitmap 内裁剪；Destination 是契约给的落笔目标（相对控件客户区）。
            // 实心面按定义覆盖整个客户区，不读 Destination。
            if (!solid)
            {
                bitmap = PlaceAtDestination(bitmap, control.ClientSize, face.Destination);
            }

            // 只有「外部给的合成切片」才补下方原生控件：采样路径（TryCapture）已按 z 序含下方像素，
            // 再叠一次会让半透明下层被合成两遍。合成切片内部已含 Composer 写者的像素，
            // OverlayBelow 会跳过这些写者（只补属性/平台面）。
            if (pixelsProvided)
            {
                using var graphics = Graphics.FromImage(bitmap);
                WinFormsSurfaceBackdropSampler.OverlayBelow(control, graphics);
            }

            var dpi = control.DeviceDpi > 0 ? control.DeviceDpi : 96;
            if (contract.CornerRadiusDip > 0f)
            {
                bitmap = ApplyCornerMask(bitmap, contract.CornerRadiusDip, dpi);
            }

            // 圆角外/玻璃透明区的 alpha 不能由控件 BackColor 承接：优先把控件背景设为透明；
            // 控件不支持时把面预合成到真实下方像素（再失败才退控件底色），避免「灰角」透出控件底色。
            if (!solid)
            {
                if (TryUseTransparentBackdrop(control))
                {
                    sourceReason += ":transparent-backdrop";
                }
                else
                {
                    bitmap = FlattenOntoBackdrop(control, bitmap, out var flattenReason);
                    sourceReason += ":" + flattenReason;
                }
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

    /// <summary>face 的窗口作用域是否属于目标窗口（DPI/几何/身份不一致 ⇒ 拒绝）。</summary>
    private static bool MatchesWindow(Control control, in SurfaceFace face, out string reason)
    {
        reason = string.Empty;
        if (Instance.WindowOf(control) is not { } window) return true;

        // 仅对 WinForms 本仓产出的窗口键（SurfaceAmbient.IdOf 的命名空间前缀）做身份比对：
        // 离屏/测试宿主自造的键无法与真实窗口对齐，几何/DPI 仍照常校验。
        if (face.Window.WindowId is { Length: > 0 } faceWindowId
            && faceWindowId.StartsWith(WinFormsWindowIdPrefix, StringComparison.Ordinal)
            && !string.Equals(faceWindowId, window.WindowId, StringComparison.Ordinal))
        {
            reason = "window-id-mismatch(" + faceWindowId + "->" + window.WindowId + ")";
            return false;
        }

        if (face.Window.WidthPx > 0 && face.Window.HeightPx > 0
            && (face.Window.WidthPx != window.WidthPx || face.Window.HeightPx != window.HeightPx))
        {
            reason = "window-geometry-mismatch(" + face.Window.WidthPx + "x" + face.Window.HeightPx
                     + "->" + window.WidthPx + "x" + window.HeightPx + ")";
            return false;
        }

        if (face.Window.Dpi > 0 && face.Window.Dpi != window.Dpi)
        {
            reason = "dpi-mismatch(" + face.Window.Dpi + "->" + window.Dpi + ")";
            return false;
        }

        return true;
    }

    /// <summary>按契约 Destination 在控件客户区内落位（未给 ⇒ 面即整块目标）。</summary>
    private static Bitmap PlaceAtDestination(Bitmap source, Size clientSize, in SurfaceRectPx destination)
    {
        if (destination.IsEmpty) return source;

        var target = new Rectangle(0, 0, Math.Max(1, clientSize.Width), Math.Max(1, clientSize.Height));
        var destinationRect = new Rectangle(
            destination.X, destination.Y, destination.Width, destination.Height);
        if (destinationRect.Location == Point.Empty && destinationRect.Size == source.Size) return source;

        var canvas = new Bitmap(target.Width, target.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using (var graphics = Graphics.FromImage(canvas))
            {
                graphics.Clear(Color.Transparent);
                graphics.DrawImage(source, destinationRect, new Rectangle(Point.Empty, source.Size), GraphicsUnit.Pixel);
            }

            source.Dispose();
            return canvas;
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    /// <summary>把控件背景设为透明（圆角外的 alpha 直接透出父级/下方像素）。</summary>
    private static bool TryUseTransparentBackdrop(Control control)
    {
        if (!ControlStyleAccess.TrySetStyle(control, ControlStyles.SupportsTransparentBackColor, true))
            return false;

        try
        {
            if (control.BackColor.A != 0) control.BackColor = Color.Transparent;
            return control.BackColor.A == 0;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>控件不支持透明背景时，把带 alpha 的面预合成到真实下方像素（失败退控件底色）。</summary>
    private static Bitmap FlattenOntoBackdrop(Control control, Bitmap face, out string reason)
    {
        if (WinFormsSurfaceBackdropSampler.TryCapture(control, out var below, out var sampleReason)
            && below is not null
            && below.Width == face.Width
            && below.Height == face.Height)
        {
            try
            {
                using (var graphics = Graphics.FromImage(below))
                {
                    graphics.CompositingMode = CompositingMode.SourceOver;
                    graphics.DrawImageUnscaled(face, 0, 0);
                }

                face.Dispose();
                reason = "flattened-below:" + sampleReason;
                return below;
            }
            catch
            {
                below.Dispose();
            }
        }

        var canvas = new Bitmap(face.Width, face.Height, PixelFormat.Format32bppPArgb);
        try
        {
            using (var graphics = Graphics.FromImage(canvas))
            {
                var background = control.BackColor;
                graphics.Clear(Color.FromArgb(255, background.R, background.G, background.B));
                graphics.DrawImageUnscaled(face, 0, 0);
            }

            face.Dispose();
            reason = "flattened-backcolor";
            return canvas;
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    private static Bitmap? ToBitmap(in SurfaceFace face, out string reason)
    {
        reason = string.Empty;
        if (face.Pixels is not { } pixels)
        {
            reason = "pixels-unavailable";
            return null;
        }

        var bitmap = SurfaceRasterFrameBitmap.ToBitmap(pixels);

        var source = face.Source;
        if (source.IsEmpty) return bitmap;
        var requested = new Rectangle(source.X, source.Y, source.Width, source.Height);
        var rect = Rectangle.Intersect(requested, new Rectangle(Point.Empty, bitmap.Size));
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            // 源矩形与帧不相交 ⇒ 明确的几何错误，不能悄悄整帧落笔。
            bitmap.Dispose();
            reason = "source-out-of-bounds";
            return null;
        }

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

    private static bool Fail(string code, out string reason)
    {
        reason = code;
        return false;
    }

    private static CarrierCapabilitySpec BuildCapabilities()
    {
        var outlets = new Dictionary<UiWriteOutlet, OutletCap>
        {
            [UiWriteOutlet.CompositeSlice] = new(true, "background-image-alpha"),
            [UiWriteOutlet.BitmapFace] = new(true, "background-image-alpha"),
            [UiWriteOutlet.ControlBackColor] = OutletCap.OpaqueOnly("winforms-backcolor-no-alpha"),
            [UiWriteOutlet.Platform] = new(false, "no-write"),
        };

        var primitives = new Dictionary<LayerPrimitive, PrimitiveCap>
        {
            [LayerPrimitive.Backdrop] = new(LayerPrimitive.Backdrop, UiCapabilityLevel.Emulated, false, "parent-sample-no-desktop"),
            [LayerPrimitive.Fill] = new(LayerPrimitive.Fill, UiCapabilityLevel.Supported, true, "gdi-fill"),
            [LayerPrimitive.Gradient] = new(LayerPrimitive.Gradient, UiCapabilityLevel.Supported, true, "gdi-gradient"),
            [LayerPrimitive.Texture] = new(LayerPrimitive.Texture, UiCapabilityLevel.Supported, true, "gdi-image"),
            [LayerPrimitive.Stroke] = new(LayerPrimitive.Stroke, UiCapabilityLevel.Supported, true, "gdi-stroke"),
            [LayerPrimitive.InnerShadow] = new(LayerPrimitive.InnerShadow, UiCapabilityLevel.Emulated, true, "gdi-approx"),
            [LayerPrimitive.Specular] = new(LayerPrimitive.Specular, UiCapabilityLevel.Emulated, true, "gdi-sheen"),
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
