
using ECS.Core;
using KernelPolicies = Modules.Frameworks.LayoutKernel.Policies;

namespace FrontEndDriven.ECS.Components;

/// <summary>
/// 父级排布声明（LY2 <c>Stack</c> + LY4 节奏）：本组件挂在**父容器**上，子项只保留自己的
/// <see cref="TConfig.ECS.Components.ProportionalLayoutComponent"/> 约束，不声明次序与坐标。
/// <para>存在本组件 ⇒ 该父的子项矩形由内核 <c>StackPolicy</c> 一次产出（间距/对齐来自本声明），
/// 行带分配（<c>ProportionalBandPolicy</c>）不再接管这组子项。</para>
/// <para>不存在 ⇒ 逐值沿用既有 Canvas/行带路径（存量 13 份配置零声明、输出不变）。</para>
/// </summary>
public struct LayoutStackComponent : IComponent
{
    /// <summary>主轴方向。</summary>
    public KernelPolicies.StackAxis Axis;

    /// <summary>
    /// 相邻项间距的节奏步长序号（LY4 <c>space.0…space.5</c>）；<c>-1</c> = 取 <see cref="Density"/> 档的默认间距。
    /// </summary>
    public int GapStep;

    /// <summary>交叉轴默认对齐。</summary>
    public KernelPolicies.StackAlign Align;

    /// <summary>主轴富余落位（无 GrowWeight 吸收者时生效）。</summary>
    public KernelPolicies.StackJustify Justify;

    /// <summary>密度档（决定默认 gap、inset 与最小边长）。</summary>
    public KernelPolicies.DensityClass Density;
}
