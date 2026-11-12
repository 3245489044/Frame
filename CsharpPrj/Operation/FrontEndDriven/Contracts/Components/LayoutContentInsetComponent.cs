
using ECS.Core;

namespace FrontEndDriven.ECS.Components;

/// <summary>
/// 声明式内容内衬（LY0 盒层真源，SEM2）：外框 → 内容框的**总**扣减量（非客户区边框 + Padding 合并值）。
/// <para>存在本组件 ⇒ 内容盒以声明值为真源；物理控件的 <c>Width−ClientSize</c> / <c>Padding</c> /
/// <c>DisplayRectangle</c> 只做校验（偏差 &gt;1 px 落诊断），不再作为布局输入。</para>
/// <para>不存在 ⇒ 逐值回退物理读数（存量配置无声明，输出不变）。</para>
/// </summary>
public struct LayoutContentInsetComponent : IComponent
{
    public int Left;

    public int Top;

    public int Right;

    public int Bottom;
}
