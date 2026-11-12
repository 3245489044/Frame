
using ECS.Core;

namespace FrontEndDriven.ECS.Components;

/// <summary>
/// 容器三盒（唯一扣减点产出的几何投影）。
/// <para>外框 <see cref="Left"/>/<see cref="Top"/>/<see cref="Width"/>/<see cref="Height"/> = <c>Control.Bounds</c> 口径（form 相对）。</para>
/// <para>内框 <see cref="ClientLeft"/>/<see cref="ClientTop"/>/<see cref="ClientWidth"/>/<see cref="ClientHeight"/> = <c>Control.ClientSize</c> 口径（外框扣非客户区边框）。</para>
/// <para>内容框 <see cref="ContentLeft"/>/<see cref="ContentTop"/>/<see cref="ContentWidth"/>/<see cref="ContentHeight"/> = 内框扣 Padding（TabControl 取 DisplayRectangle）——子控件唯一可达成区。</para>
/// <para>扣减只在 <c>LayoutComponentWriter</c> 的唯一写入点做一次；其余环节只读内容框/内框，不再各自扣 border/padding。</para>
/// </summary>
public struct ContainerSizeComponent : IComponent
{
    public int Width;

    public int Height;

    public int Left;

    public int Top;

    public int ClientLeft;

    public int ClientTop;

    public int ClientWidth;

    public int ClientHeight;

    public int ContentLeft;

    public int ContentTop;

    public int ContentWidth;

    public int ContentHeight;

    public readonly bool IsValid => Width > 0 && Height > 0;

    /// <summary>内容框是否已由唯一写入点填充（手建组件只填外框时走读侧单点扣减兜底）。</summary>
    public readonly bool HasContentBox => ContentWidth > 0 && ContentHeight > 0;
}
