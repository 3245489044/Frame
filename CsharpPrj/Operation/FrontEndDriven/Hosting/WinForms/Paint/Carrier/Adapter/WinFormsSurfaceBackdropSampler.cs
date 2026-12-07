#nullable enable

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using FrontEndDriven.WinForms.Paint.Carrier.Present;
using FrontEndDriven.WinForms.Paint.Carrier.Refresh;
using FrontEndDriven.WinForms.Paint.Carrier.Skin;
using Share.SurfacePaint.Carrier;

namespace FrontEndDriven.WinForms.Paint.Carrier.Adapter;

/// <summary>
/// WinForms 背板采样（**载体侧唯一实现**）：真正取「目标控件下方」的像素，而不是用页色/父链常量冒充。
/// <para>
/// WinForms 子 HWND 结构上不能看到兄弟像素，所以采样顺序必须是显式的 z 序走查：
/// ① 整窗合成图（已含页场/卡面）作基座；② 沿祖先链由外向内，逐层补父级底色；
/// ③ 每层只绘制**位于目标之下**的兄弟（<c>Controls.GetChildIndex</c> 更大者；索引 0 在 z 序顶部），
/// 并按从最底层到紧邻目标的顺序叠加；不绘目标自身及其上方兄弟。
/// </para>
/// <para>
/// 圆角/DPI/透明背景限制不在这里裁决：采样恒返回目标客户区大小的物理像素位图（alpha 保留），
/// 圆角遮罩与出口 alpha 处理由 <see cref="WinFormsSurfaceCarrierAdapter"/> 统一落笔。
/// </para>
/// </summary>
internal static class WinFormsSurfaceBackdropSampler
{
    [ThreadStatic] private static bool t_rendering;

    /// <summary>采样目标下方像素（自动优先用本窗合成图作基座）。</summary>
    /// <param name="target">目标控件。</param>
    /// <param name="bitmap">目标客户区大小的位图（调用方负责释放）。</param>
    /// <param name="reason">采样来源/失败原因码。</param>
    internal static bool TryCapture(Control target, out Bitmap? bitmap, out string reason)
        => TryCapture(target, null, out bitmap, out reason);

    /// <summary>
    /// 采样目标下方像素，并以 <paramref name="basePixels"/>（本窗合成图/face 切片）为基座。
    /// <para>基座只提供「已合成面」，下方原生控件（属性面/平台面）仍由 z 序走查补上。</para>
    /// </summary>
    /// <param name="target">目标控件。</param>
    /// <param name="basePixels">基座位图（窗体客户区像素；null ⇒ 自动取本窗合成图或页场）。</param>
    /// <param name="bitmap">采样结果（调用方负责释放）。</param>
    /// <param name="reason">采样来源/失败原因码。</param>
    internal static bool TryCapture(Control target, Bitmap? basePixels, out Bitmap? bitmap, out string reason)
    {
        bitmap = null;
        reason = string.Empty;
        if (target is null || target.IsDisposed || !target.IsHandleCreated)
        {
            reason = "target-not-ready";
            return false;
        }

        var form = target.FindForm();
        if (form is null || form.IsDisposed || !form.IsHandleCreated)
        {
            reason = "window-not-ready";
            return false;
        }

        var size = target.ClientSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            reason = "empty-target";
            return false;
        }

        if (t_rendering)
        {
            reason = "reentrant";
            return false;
        }

        Bitmap? result = null;
        try
        {
            t_rendering = true;
            var origin = form.PointToClient(target.PointToScreen(Point.Empty));
            var crop = new Rectangle(origin, size);
            var window = new Rectangle(Point.Empty, form.ClientSize);

            result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            using var graphics = Graphics.FromImage(result);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.Clear(Color.Transparent);

            var baseReason = DrawBase(graphics, target, form, crop, window, basePixels);
            // 已有合成基座时只补「下层原生控件」；没有基座时才用父级底色补空缺（避免把卡面玻璃擦成灰块）。
            // 合成基座本身已含 Composer 写者的像素，故这些兄弟不再重画（否则半透明下层被合成两遍）。
            DrawBelow(
                graphics, target, form,
                fillParentBackground: baseReason is "page-field" or "page-color",
                skipCompositeOwned: baseReason is "window-composite");

            bitmap = result;
            result = null;
            reason = baseReason;
            return true;
        }
        catch (Exception error)
        {
            reason = "sample-failed:" + error.GetType().Name;
            return false;
        }
        finally
        {
            t_rendering = false;
            result?.Dispose();
        }
    }

    /// <summary>
    /// 取目标客户区下方像素的平均不透明色（属性通道 <c>BackColor</c> 的真实基色）。
    /// </summary>
    /// <param name="target">目标控件。</param>
    /// <param name="argb">平均色（A=255）。</param>
    /// <param name="reason">采样原因码。</param>
    internal static bool TryAverage(Control target, out int argb, out string reason)
    {
        argb = 0;
        if (!TryCapture(target, out var bitmap, out reason) || bitmap is null) return false;

        using (bitmap)
        {
            return TryAverage(bitmap, out argb, out reason);
        }
    }

    /// <summary>
    /// 取位图的平均不透明色（载体侧唯一实现；与 <see cref="TryAverage(Control, out int, out string)"/> 同一语义）。
    /// <para>一个不透明像素都没有 ⇒ 返回 false + <c>sample-empty</c>，不把「采样无结果」压成黑色有效值。</para>
    /// </summary>
    /// <param name="bitmap">待采样的位图（调用方负责生命周期）。</param>
    /// <param name="argb">平均色（A=255）。</param>
    /// <param name="reason">采样原因码（失败为 <c>sample-empty:all-transparent</c>）。</param>
    internal static bool TryAverage(Bitmap bitmap, out int argb, out string reason)
    {
        argb = 0;
        reason = string.Empty;
        long r = 0, g = 0, b = 0, count = 0;
        var stride = Math.Max(1, Math.Min(bitmap.Width, bitmap.Height) / 12);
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

        if (count == 0)
        {
            reason = UiReason.Format("sample-empty", "all-transparent");
            return false;
        }

        argb = Color.FromArgb(255, (int)(r / count), (int)(g / count), (int)(b / count)).ToArgb();
        return true;
    }

    /// <summary>
    /// 把目标下方像素叠加到调用方画布（用于给已有切片补上原生下层控件；不读/不写目标自身）。
    /// </summary>
    /// <param name="target">目标控件。</param>
    /// <param name="graphics">目标坐标系的绘制面。</param>
    internal static void OverlayBelow(Control target, Graphics graphics)
    {
        if (t_rendering || graphics is null) return;
        var form = target.FindForm();
        if (form is null || form.IsDisposed) return;

        t_rendering = true;
        try
        {
            // 调用方画布已含整窗合成像素：Composer 写者的兄弟不得再画（二次合成）。
            DrawBelow(graphics, target, form, fillParentBackground: false, skipCompositeOwned: true);
        }
        finally
        {
            t_rendering = false;
        }
    }

    private static string DrawBase(
        Graphics graphics, Control target, Form form, Rectangle crop, Rectangle window, Bitmap? basePixels)
    {
        var provided = basePixels ?? TryComposite(form);
        if (provided is not null)
        {
            var source = Rectangle.Intersect(crop, new Rectangle(Point.Empty, provided.Size));
            if (source.Width > 0 && source.Height > 0)
            {
                graphics.DrawImage(
                    provided,
                    new Rectangle(source.X - crop.X, source.Y - crop.Y, source.Width, source.Height),
                    source,
                    GraphicsUnit.Pixel);
                return "window-composite";
            }
        }

        // 没有合成图 ⇒ 页场（真实像素层）或不透明页底。页场是窗口级同一张图，不是控件树常量。
        var pageField = SurfaceRefreshHost.LookupSnapshot(form).Snapshot?.PageField;
        if (pageField is not null && pageField.Width == window.Width && pageField.Height == window.Height)
        {
            graphics.DrawImageUnscaled(pageField, -crop.X, -crop.Y);
            return "page-field";
        }

        graphics.Clear(Color.FromArgb(255, form.BackColor.R, form.BackColor.G, form.BackColor.B));
        return "page-color";
    }

    private static Bitmap? TryComposite(Form form)
        => SurfacePresentHost.TryGetComposite(form, out var composite, out _) ? composite : null;

    /// <summary>沿祖先链由外向内走查：补父级底色（仅无合成基座时），只绘“位于目标之下”的兄弟。</summary>
    private static void DrawBelow(
        Graphics graphics, Control target, Form form, bool fillParentBackground, bool skipCompositeOwned)
    {
        var path = new List<Control>();
        for (Control? current = target; current is not null; current = current.Parent) path.Add(current);
        path.Reverse(); // form ... target

        for (var i = 1; i < path.Count; i++)
        {
            var child = path[i];
            var parent = child.Parent;
            if (parent is null || parent.IsDisposed) continue;

            // 只补目标**直接父级**的显式底色：中间祖先多为玻璃容器，用 BackColor 覆盖会把合成卡面擦掉。
            if (fillParentBackground && ReferenceEquals(parent, target.Parent) && !ReferenceEquals(parent, form))
            {
                FillControlBackground(graphics, target, parent);
            }

            var index = SafeIndex(parent, child);
            // WinForms Controls[0] 位于 z 序顶部：index+1..Count-1 才在目标之下。
            // 从 Count-1 向 index+1 遍历 = 从最底层向紧邻目标叠加，顺序与真实合成一致。
            foreach (var siblingIndex in BelowSiblingIndices(index, parent.Controls.Count))
            {
                var sibling = parent.Controls[siblingIndex];
                DrawControl(graphics, target, sibling, skipCompositeOwned);
            }
        }
    }

    /// <summary>下方兄弟的绘制顺序（最底层 → 紧邻目标；纯索引逻辑，可离线回归）。</summary>
    internal static IEnumerable<int> BelowSiblingIndices(int targetIndex, int count)
    {
        for (var siblingIndex = count - 1; siblingIndex > targetIndex; siblingIndex--)
        {
            if (siblingIndex >= 0) yield return siblingIndex;
        }
    }

    private static int SafeIndex(Control parent, Control child)
    {
        try
        {
            return parent.Controls.GetChildIndex(child);
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }

    private static void FillControlBackground(Graphics graphics, Control target, Control source)
    {
        if (source.Width <= 0 || source.Height <= 0) return;

        var rect = ToTarget(target, source, new Rectangle(Point.Empty, source.ClientSize));
        if (rect.Width <= 0 || rect.Height <= 0) return;

        var background = source.BackColor;
        if (background.A == 0) return;
        using var brush = new SolidBrush(Color.FromArgb(background.A, background.R, background.G, background.B));
        graphics.FillRectangle(brush, rect);
    }

    private static void DrawControl(Graphics graphics, Control target, Control source, bool skipCompositeOwned)
    {
        if (source is null || source.IsDisposed) return;
        // 合成基座里已有 Composer 写者的像素：再画一遍即二次合成（半透明下层叠两遍）。
        // 属性/平台面由平台绘制、不在合成图内，仍需按 z 序补上。
        if (skipCompositeOwned && SurfacePixelPlanRules.Of(source).Writer == SurfaceWriterKind.Composer) return;
        // 父级不可见时 WinForms 的 Visible 恒为 false；离线/测试宿主仍按 z 序取真实像素。
        var visible = source.Visible || (source.Parent is { } parent && !parent.Visible);
        if (!visible) return;
        if (source.Width <= 0 || source.Height <= 0) return;
        if (!source.IsHandleCreated) return;

        var destination = ToTarget(target, source, new Rectangle(Point.Empty, source.ClientSize));
        if (destination.Width <= 0 || destination.Height <= 0) return;

        Bitmap? image = null;
        try
        {
            image = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            source.DrawToBitmap(image, new Rectangle(0, 0, source.Width, source.Height));
            graphics.DrawImageUnscaled(image, destination.X, destination.Y);
        }
        catch
        {
            // 单个下层控件采不到不构成整体失败：背板仍由父级/基座承接（缺失即透明，不伪造像素）。
        }
        finally
        {
            image?.Dispose();
        }
    }

    private static Rectangle ToTarget(Control target, Control source, Rectangle sourceRect)
    {
        var origin = target.PointToClient(source.PointToScreen(Point.Empty));
        return new Rectangle(origin.X + sourceRect.X, origin.Y + sourceRect.Y, sourceRect.Width, sourceRect.Height);
    }
}
