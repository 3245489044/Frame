#nullable enable

using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Foundation;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using Share.Conversation.Rendering.Surface;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Raster;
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

    /// <summary>取样来源（唯一枚举：属性通道基色取自哪一层）。</summary>
    internal enum FrostSource
    {
        /// <summary>不可用（调用方保留原底色）。</summary>
        None = 0,

        /// <summary>内容层（真磨砂：背板有内容像素）。</summary>
        Content = 1,

        /// <summary>页场层（磨砂页场：低频背景，**不等于有内容**）。</summary>
        PageField = 2,
    }

    /// <summary>一次取样结果：色 + 来源 + 机器词（来源决定日志与判据口径）。</summary>
    internal readonly record struct FrostSample(int Argb, FrostSource Source)
    {
        /// <summary>来源的机器词（诊断/日志逐条可对账）。</summary>
        internal string Reason => Source switch
        {
            FrostSource.Content => "frost-content",
            FrostSource.PageField => "frost-pagefield",
            _ => "frost-unavailable",
        };
    }

    /// <summary>
    /// 取本控件矩形内的低通采样色（不可用 ⇒ false，调用方保留原底色）。
    /// <para>来源是**有序表**（内容层 → 页场层），首个可用即返回；页场是低频背景，只能作为属性面的合成基色，
    /// 不得据此宣称玻璃 blur 可用。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="argb">不透明采样色。</param>
    internal static bool TryBehind(Control control, out int argb)
    {
        argb = 0;
        if (!TrySample(control, out var sample)) return false;
        argb = sample.Argb;
        return true;
    }

    /// <summary>取样（带来源）：供日志/归因读取「这条基色来自哪一层」。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="sample">取样结果（失败时为 default）。</param>
    internal static bool TrySample(Control control, out FrostSample sample)
    {
        sample = default;
        if (!SkinMaterialCatalog.PropertyFrost || !AppliesTo(control)) return false;
        return TrySampleCore(control, out sample);
    }

    /// <summary>
    /// 背板采样（**不施加属性通道门控**）：供自绘叶子（Button/CheckBox）取「与自己周围一致」的底色。
    /// <para>叶子的像素出口 = 烘焙位图 + 不透明 <c>BackColor</c>；原生控件没有逐控件 alpha 通道，
    /// 用真实背板采样替代固定页底色是该载体能做到的最好近似（否则控件永远是页面底色的色块）。</para>
    /// </summary>
    /// <param name="control">目标控件。</param>
    /// <param name="argb">不透明采样色。</param>
    internal static bool TryBehindUngated(Control control, out int argb)
    {
        argb = 0;
        if (!TrySampleCore(control, out var sample)) return false;
        argb = sample.Argb;
        return true;
    }

    private static bool TrySampleCore(Control control, out FrostSample sample)
    {
        sample = default;
        if (control.IsDisposed || !control.IsHandleCreated) return false;
        var form = control.FindForm();
        if (form is null) return false;

        // ① 内容层（真磨砂）：缓存键 = 帧版本 + 矩形 + DPI（版本是结构事实，不用对象哈希）。
        var frame = SurfaceWindowBackdropSource.Current(form);
        if (frame.Available && frame.Content is Bitmap content && content.Width > 0 && content.Height > 0)
        {
            if (!TryContentRect(control, form, frame, content, out var rect)) return false;

            var cache = Caches.GetValue(control, static _ => new FrostCache());
            if (cache.Valid
                && cache.Source == FrostSource.Content
                && cache.Version == frame.Version
                && cache.Rect == rect
                && cache.Dpi == control.DeviceDpi)
            {
                sample = new FrostSample(cache.Argb, FrostSource.Content);
                return true;
            }

            if (!SurfaceRaster.TryAverageArgb(content, rect, out var argb)) return false;
            cache.Valid = true;
            cache.Source = FrostSource.Content;
            cache.Version = frame.Version;
            cache.Rect = rect;
            cache.Dpi = control.DeviceDpi;
            cache.Argb = argb;
            sample = new FrostSample(argb, FrostSource.Content);
            return true;
        }

        // ② 页场层（磨砂页场）：物理像素位图，控件矩形不过 DIP 往返；每次现算（挂接期采样，缓存反而要版本键）。
        var pageField = SurfaceWindowBackdropSource.CurrentPageField(form);
        if (pageField is null || pageField.Width <= 0 || pageField.Height <= 0) return false;
        var client = form.PointToClient(control.PointToScreen(Point.Empty));
        var pageRect = Rectangle.Intersect(
            new Rectangle(client, control.Size), new Rectangle(Point.Empty, pageField.Size));
        if (pageRect.Width <= 0 || pageRect.Height <= 0) return false;
        if (!SurfaceRaster.TryAverageArgb(pageField, pageRect, out var pageArgb)) return false;
        sample = new FrostSample(pageArgb, FrostSource.PageField);
        return true;
    }

    /// <summary>控件矩形 → 内容层取样矩形（DIP 几何换算；换算实现单源 = <see cref="SurfaceFaceGeometry"/>）。</summary>
    private static bool TryContentRect(
        Control control, Form form, SurfaceTextureFrame frame, Bitmap content, out Rectangle rect)
    {
        var viewport = SurfaceAmbient.ViewportOf(control);
        var scale = viewport.Scale > 0f ? viewport.Scale : 1f;
        var client = form.PointToClient(control.PointToScreen(Point.Empty));
        var boundsDip = new Rectangle(
            (int)Math.Round(client.X / scale),
            (int)Math.Round(client.Y / scale),
            Math.Max(1, (int)Math.Round(control.Width / scale)),
            Math.Max(1, (int)Math.Round(control.Height / scale)));
        var geometry = SurfaceFaceGeometry.ForCard(boundsDip, viewport, null);
        var requested = SurfaceFaceGeometry.BackdropRequestPixels(geometry, content.Size, frame);
        rect = Rectangle.Intersect(requested, new Rectangle(Point.Empty, content.Size));
        return rect.Width > 0 && rect.Height > 0;
    }

    private sealed class FrostCache
    {
        internal bool Valid;
        internal FrostSource Source;
        internal long Version = -1;
        internal Rectangle Rect;
        internal int Dpi;
        internal int Argb;
    }
}
