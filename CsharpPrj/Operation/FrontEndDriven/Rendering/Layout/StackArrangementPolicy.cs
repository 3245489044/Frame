#nullable enable

using System.Collections.Generic;
using ECS.Core;
using FrontEndDriven.ECS.Components;
using FrontEndDriven.ECS.Systems;
using KernelAbstractions = Modules.Frameworks.LayoutKernel.Abstractions;
using KernelArrangeInput = Modules.Frameworks.LayoutKernel.Policies.ArrangeInput;
using KernelArrangePolicy = Modules.Frameworks.LayoutKernel.Policies.ArrangePolicy;
using KernelArrangeRule = Modules.Frameworks.LayoutKernel.Policies.ArrangeRule;
using KernelPolicies = Modules.Frameworks.LayoutKernel.Policies;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 父级 <c>Stack</c> 排布适配（LY2 + LY4）：把父容器的 <see cref="LayoutStackComponent"/> 与子项既有
/// <see cref="ProportionalLayoutComponent"/> 约束映射成内核输入，算法唯一实现在
/// <see cref="KernelPolicies.StackPolicy"/>——本类只做 Entity ↔ 节点标识 / 声明值的映射，禁止复制排布公式。
/// </summary>
internal static class StackArrangementPolicy
{
    /// <summary>Stack 路径的生效约束标记（不参与 min/ratio 判定，写入分配记录供诊断取证）。</summary>
    internal const string EffectiveStack = "stack";

    /// <summary>
    /// 生成父相对矩形（物理 px）；<paramref name="output"/> 按子项声明序追加。
    /// 返回主轴总亏空（0 = 父内容框可容纳），只记账、不做溢出动作。
    /// </summary>
    internal static int Arrange(
        EntityManager entityManager,
        in LayoutStackComponent declaration,
        IReadOnlyList<Entity> children,
        int parentWidth,
        int parentHeight,
        int dpi,
        List<ProportionalLayoutPolicy.Result> output)
    {
        if (children.Count == 0 || parentWidth <= 0 || parentHeight <= 0)
            return 0;

        bool vertical = declaration.Axis == KernelPolicies.StackAxis.Vertical;
        var items = new KernelPolicies.StackItem[children.Count];
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            var prop = entityManager.GetComponent<ProportionalLayoutComponent>(child);
            int growWeight = LayoutSystem.ResolveGrowWeight(prop);

            var mainConstraint = vertical
                ? KernelPolicies.AxisConstraint.FromRatio(prop.Height, prop.MinHeightDip, prop.ShrinkPriority, growWeight)
                : KernelPolicies.AxisConstraint.FromRatio(prop.Width, prop.MinWidthDip, prop.ShrinkPriority, growWeight);
            var crossConstraint = vertical
                ? KernelPolicies.AxisConstraint.FromRatio(prop.Width, prop.MinWidthDip, prop.ShrinkPriority, growWeight)
                : KernelPolicies.AxisConstraint.FromRatio(prop.Height, prop.MinHeightDip, prop.ShrinkPriority, growWeight);

            items[i] = new KernelPolicies.StackItem(
                new KernelAbstractions.LayoutNodeId(child.Id, child.Version),
                mainConstraint,
                crossConstraint);
        }

        // 间距唯一来源：显式步长（space.N）优先，否则取密度档默认值（LY4）。
        int gapPx = declaration.GapStep >= 0
            ? KernelPolicies.SpacingScalePolicy.StepPx(declaration.GapStep, dpi)
            : KernelPolicies.SpacingScalePolicy.Resolve(declaration.Density, dpi).GapPx;

        var rule = new KernelPolicies.StackRule(declaration.Axis, gapPx, declaration.Align, declaration.Justify);
        // 排布唯一入口（LY2）：Stack 是 Arrange(rule) 的一个分支，不绕过入口直调策略。
        var arranged = KernelArrangePolicy.Arrange(
            KernelArrangeRule.ForStack(rule),
            KernelArrangeInput.ForStack(parentWidth, parentHeight, dpi, items));

        for (int i = 0; i < arranged.Boxes.Count; i++)
        {
            var box = arranged.Boxes[i];
            // StackBox 与 children 同序（内核按输入顺序产出）：无需反查映射表。
            output.Add(new ProportionalLayoutPolicy.Result(
                children[i],
                box.Left,
                box.Top,
                box.Width,
                box.Height,
                box.Width,
                0,
                EffectiveStack,
                0));
        }

        return arranged.OverflowPx;
    }
}
