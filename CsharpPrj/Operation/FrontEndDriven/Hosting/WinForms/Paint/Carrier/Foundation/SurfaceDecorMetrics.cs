#nullable enable

using System.Windows.Forms;
using Share.SurfacePaint.Compat;
using Share.SurfacePaint.Geometry;
using UiBackend;

namespace FrontEndDriven.WinForms.Paint.Carrier.Foundation;

/// <summary>
/// 装饰换算的定义域解析器（布局侧唯一取数入口；**类内不含第二份换算**）。
/// <para>
/// 口径（唯一）：换算定义域 = <c>(material, scale)</c>，公式唯一实现 =
/// <see cref="SurfaceFaceGeometry.ComputeInsetPx"/>（单边内衬：描边 / 内阴影 / 高光环，向卡内）与
/// <see cref="SurfaceFaceGeometry.ComputePadPx"/>（单边外扩：阴影可达半径，向卡外）。
/// 本类只做 <c>Control → (material, scale)</c> 的解析，不定义新定义域、不另算一遍。
/// </para>
/// <para>
/// 解析走**声明侧**：族槽（<see cref="WinFormsControlFamilyMap"/>）→ 清册族绘制材质 → DPI 归一。
/// 禁止读 <c>SkinDecorator</c> 的附着状态（布局层不得反向依赖绘制层）；因此当描述符 <c>SkinRefs</c>
/// 覆盖族槽时，本解析可能与实际绘制材质不同——属已登记偏差，不在此处补第二条链。
/// </para>
/// <para>
/// 内衬只由 <see cref="LayoutInsetPx"/> 供布局消费（<c>LayoutComponentWriter.ResolveContentInset</c> 是唯一扣减点）；
/// 外扩只由绘制侧直调 <see cref="SurfaceFaceGeometry.ComputePadPx"/>。两条语义各有一个显式入口，
/// 不再保留「同时产出外扩/内衬、却无人消费」的装饰盒中间态。
/// </para>
/// </summary>
internal static class SurfaceDecorMetrics
{
    /// <summary>
    /// 布局唯一扣减量（像素；由 <c>LayoutComponentWriter.ResolveContentInset</c> 消费）。
    /// <para>内容框必须让开描边/内阴影/高光环，否则子控件不透明底会把装饰压住。
    /// 取不到控件/族/材质 ⇒ 0（此时绘制侧同样无装饰可压）。</para>
    /// </summary>
    internal static int LayoutInsetPx(Control? control)
    {
        if (control is null || control.IsDisposed) return 0;

        var family = WinFormsControlFamilyMap.Resolve(control, null);
        if (family is null) return 0;

        var material = SkinMaterialCatalog.FamilyDraw(family.MaterialSlot);
        if (material is null) return 0;

        // scale 口径 = 绘制侧 SurfaceViewport.Scale（dpi/96，DIP → 像素），与 SkinDecorator 的外扩同式。
        var scale = BorderUnits.NormalizeDpi(control.DeviceDpi) / BorderUnits.BaseDpi;
        return SurfaceFaceGeometry.ComputeInsetPx(material, scale);
    }
}
