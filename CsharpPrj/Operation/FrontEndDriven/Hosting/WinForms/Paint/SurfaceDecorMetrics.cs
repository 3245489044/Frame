#nullable enable

using System.Windows.Forms;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Geometry;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint;

/// <summary>
/// 装饰 → 盒模型的**唯一换算点**（一份声明、一处换算、布局与绘制共用）。
/// <para>
/// 输入 = 表面材质栈（`Config\ui\appearance.ushar` → 解析材质 → 控件族槽位），
/// 输出 = 每边两类量：<see cref="DecorBox.OutsetPx"/>（阴影向外可达，绘制要画到卡外，布局必须占位）与
/// <see cref="DecorBox.InsetPx"/>（描边/润边/环绕卡边界向内，内容框必须让出）。
/// </para>
/// <para>
/// 布局侧只经 <see cref="LayoutInsetPx"/> 取数（<c>LayoutComponentWriter.ResolveContentInset</c> 是唯一扣减点），
/// 绘制侧只经 <see cref="SurfaceFaceGeometry.ComputePadPx"/> 取外扩——两侧输入同源，禁止各自另算。
/// </para>
/// </summary>
internal static class SurfaceDecorMetrics
{
    /// <summary>装饰盒（像素；四边同值）。</summary>
    /// <param name="OutsetPx">单边外扩（阴影可达半径，已按渲染同一口径夹取）。</param>
    /// <param name="InsetPx">单边内衬（描边/润边/环的最大厚度）。</param>
    internal readonly record struct DecorBox(int OutsetPx, int InsetPx)
    {
        /// <summary>无装饰（取不到物理控件/族/材质）。</summary>
        public static readonly DecorBox Zero = new(0, 0);
    }

    /// <summary>控件 → 装饰盒（族槽位 → 材质 → 层栈换算；任一环缺失 ⇒ <see cref="DecorBox.Zero"/>）。</summary>
    internal static DecorBox Of(Control? control)
    {
        if (control is null || control.IsDisposed) return DecorBox.Zero;

        var family = WinFormsControlFamilyMap.Resolve(control, null);
        if (family is null) return DecorBox.Zero;

        var material = SkinMaterialCatalog.FamilyDraw(family.MaterialSlot);
        if (material is null) return DecorBox.Zero;

        // 与绘制侧同一视口口径（SkinDecorator 的 scale 同式），否则高 DPI 下布局与画面差半个像素级。
        var dpi = BorderUnits.NormalizeDpi(control.DeviceDpi);
        var scale = BorderUnits.BaseDpi / dpi;
        return new DecorBox(
            SurfaceFaceGeometry.ComputePadPx(material, scale),
            SurfaceFaceGeometry.ComputeInsetPx(material, scale));
    }

    /// <summary>
    /// 布局唯一扣减量（像素；由 <c>LayoutComponentWriter.ResolveContentInset</c> 消费）。
    /// <para>取 <see cref="Of"/> 的内衬：内容框必须让开描边/润边/环，否则子控件不透明底会把装饰压住。</para>
    /// </summary>
    internal static int LayoutInsetPx(Control? control) => Of(control).InsetPx;
}
