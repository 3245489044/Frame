
using ECS.Core;

namespace FrontEndDriven.ECS.Components;

/// <summary>
/// 设计画布令牌（DIP）：内容配置声明的固定画布尺寸（如 AgentRuntimeUI 的 1280×940）。
/// <para>为什么需要：配置里固定画布 + 子节点按父容器百分比布局，若父容器直接铺满客户区，
/// 横向/纵向会被各自拉伸成不同比例（各向异性），字体/圆角/描边仍是绝对值 ⇒ 画面被拉宽、看不清。
/// 本组件把「画布尺寸」作为事实交给布局基准：基准按等比 <c>min(hostW/designW, hostH/designH)</c>
/// 居中留边，子节点百分比只在缩放后的画布内生效。</para>
/// <para>写入点唯一 = <c>ConfigDrivenControlFactory.CreateRootEntity</c>（仅当 <c>form.width/height</c> 为正）。</para>
/// </summary>
public struct DesignCanvasComponent : IComponent
{
    /// <summary>设计画布宽（DIP，96 基准）。</summary>
    public int WidthDip;

    /// <summary>设计画布高（DIP，96 基准）。</summary>
    public int HeightDip;

    public readonly bool IsValid => WidthDip > 0 && HeightDip > 0;
}
