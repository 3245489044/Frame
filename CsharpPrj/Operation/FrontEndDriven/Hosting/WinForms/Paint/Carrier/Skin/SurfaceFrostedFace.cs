#nullable enable

using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Geometry;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Skin;

/// <summary>
/// L1 磨砂底色采样：属性通道控件（TextBox/List 系列）无法承载逐像素 alpha，
/// 用**窗口背板的低通采样色**替代页面底色作为合成基色，再由材质 fill 叠色 ⇒ 观感近似磨砂。
/// <para>单一来源：背板 = <see cref="SurfaceWindowBackdropSource.Current"/> 同一帧；不另采一次窗口。</para>
/// <para>边界：这是 emulated（文字背后无实时模糊），只在声明 <c>property_frost=on</c> 的档位生效。</para>
/// <para><b>刷新契约（静态）</b>：底色在 Attach 期采样一次；帧版本只作缓存键，不做「逐帧重投影」。
/// 要逐帧刷新必须在刷新回调里重投影，而不是让本类自己触发。E7 的结论：<see cref="SurfaceWindowBackdropSource.Current"/>
/// 是只读投影（只返回已发布的整帧），采集进行中的位图留在 <c>CapturePass</c> 内、不会从这里读到。</para>
/// </summary>
internal static class SurfaceFrostedFace
{
    private static readonly ConditionalWeakTable<Control, FrostCache> Caches = new();

    /// <summary>
    /// 该控件是否走 L1 磨砂采样：判据 = 族表给它的材质槽是否为属性面槽
    /// （**单一分类器** = <see cref="WinFormsControlFamilyMap"/>；本类不再列一遍控件种类，避免两处枚举漂移）。
    /// </summary>
    /// <param name="control">目标控件。</param>
    internal static bool AppliesTo(Control control)
        => WinFormsControlFamilyMap.Resolve(control, null)?.MaterialSlot == SurfaceSlotNames.ControlFace;

    /// <summary>取本控件矩形内的背板低通采样色（不可用 ⇒ false，调用方保留原底色）。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="argb">不透明采样色。</param>
    internal static bool TryBehind(Control control, out int argb)
    {
        argb = 0;
        if (!SkinMaterialCatalog.PropertyFrost || !AppliesTo(control)) return false;
        if (control.IsDisposed || !control.IsHandleCreated) return false;
        var form = control.FindForm();
        if (form is null) return false;

        var frame = SurfaceWindowBackdropSource.Current(form);
        if (!frame.Available || frame.Content is not Bitmap image || image.Width <= 0 || image.Height <= 0)
            return false;

        var viewport = SurfaceAmbient.ViewportOf(control);
        var scale = viewport.Scale > 0f ? viewport.Scale : 1f;
        var client = form.PointToClient(control.PointToScreen(Point.Empty));
        var boundsDip = new Rectangle(
            (int)Math.Round(client.X / scale),
            (int)Math.Round(client.Y / scale),
            Math.Max(1, (int)Math.Round(control.Width / scale)),
            Math.Max(1, (int)Math.Round(control.Height / scale)));
        var geometry = SurfaceFaceGeometry.ForCard(boundsDip, viewport, null);
        var requested = SurfaceFaceGeometry.BackdropRequestPixels(geometry, image.Size, frame);
        var rect = Rectangle.Intersect(requested, new Rectangle(Point.Empty, image.Size));
        if (rect.Width <= 0 || rect.Height <= 0) return false;

        var cache = Caches.GetValue(control, static _ => new FrostCache());
        if (cache.Valid && cache.Version == frame.Version && cache.Rect == rect && cache.Dpi == control.DeviceDpi)
        {
            argb = cache.Argb;
            return true;
        }

        var stride = Math.Max(1, Math.Min(rect.Width, rect.Height) / 16);
        long r = 0, g = 0, b = 0, count = 0;
        for (var y = rect.Top; y < rect.Bottom; y += stride)
        {
            for (var x = rect.Left; x < rect.Right; x += stride)
            {
                var pixel = image.GetPixel(x, y);
                if (pixel.A == 0) continue;
                r += pixel.R;
                g += pixel.G;
                b += pixel.B;
                count++;
            }
        }

        if (count == 0) return false;
        argb = Color.FromArgb(255, (int)(r / count), (int)(g / count), (int)(b / count)).ToArgb();
        cache.Valid = true;
        cache.Version = frame.Version;
        cache.Rect = rect;
        cache.Dpi = control.DeviceDpi;
        cache.Argb = argb;
        return true;
    }

    private sealed class FrostCache
    {
        internal bool Valid;
        internal long Version = -1;
        internal Rectangle Rect;
        internal int Dpi;
        internal int Argb;
    }
}
