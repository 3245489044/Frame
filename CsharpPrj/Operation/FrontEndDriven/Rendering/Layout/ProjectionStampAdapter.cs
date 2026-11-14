#nullable enable

using System.Windows.Forms;
using FrontEndDriven.ECS.Components;
using TConfig.ECS.Components;
using KernelStamp = Modules.Frameworks.LayoutKernel.Geometry.ProjectionStamp;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 投影签名的载体适配（唯一平台构造点）：ECS 组件 / WinForms 控件 → 内核值对象。
/// <para>值类型与幂等判据已下沉到内核（单源）；本类只保留「读平台属性」这一必要适配，不定义第二套值。</para>
/// </summary>
internal static class ProjectionStampAdapter
{
    /// <summary>ECS 目标（父相对：ComputedLayout − ECS 父原点）。</summary>
    public static KernelStamp From(in ComputedLayoutComponent layout, int relLeft, int relTop)
        => new(relLeft, relTop, layout.Width, layout.Height, layout.Generation);

    /// <summary>已投影标记。</summary>
    public static KernelStamp From(in ProjectedLayoutComponent projected)
        => new(projected.Left, projected.Top, projected.Width, projected.Height, projected.Generation);

    /// <summary>物理读回（控件当前父相对 Bounds）。</summary>
    public static KernelStamp From(Control control)
        => new(control.Left, control.Top, control.Width, control.Height);
}
