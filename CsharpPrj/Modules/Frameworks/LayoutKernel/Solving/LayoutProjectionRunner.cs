#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.LayoutKernel.Scheduling;

namespace Modules.Frameworks.LayoutKernel.Solving;

/// <summary>单个投影目标的执行结果（是否实际写入 / 是否触发了基准回流）。</summary>
public readonly record struct ProjectionStep(bool Wrote, bool NeedsCalibration);

/// <summary>一次投影的度量。</summary>
public readonly record struct LayoutProjectionOutcome(
    int Passes,
    int TotalChanged,
    int ChangedLastPass,
    bool Converged,
    bool NeedsReflowAfterProjection);

/// <summary>
/// 投影趟循环骨架：单次投影内部迭代至无变化，上限来自阈值单源。
/// <para>父先子后的目标排序与每目标的判定/写入由调用方提供（内核只保证"零产出即收敛"与趟数上限）。</para>
/// </summary>
public sealed class LayoutProjectionRunner<TNode>
    where TNode : struct, IEquatable<TNode>
{
    public LayoutProjectionOutcome Run(
        IReadOnlyList<TNode> targets,
        Func<TNode, int, ProjectionStep> project)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(project);

        int totalChanged = 0;
        int changedLastPass = 0;
        int passes = 0;
        bool converged = false;
        bool needsReflow = false;

        for (; passes < LayoutConvergencePolicy.MaxProjectionPasses; passes++)
        {
            changedLastPass = 0;
            foreach (var target in targets)
            {
                var step = project(target, passes);
                if (step.Wrote)
                    changedLastPass++;
                needsReflow |= step.NeedsCalibration;
            }

            totalChanged += changedLastPass;
            if (changedLastPass == 0)
            {
                passes++;
                converged = true;
                break;
            }
        }

        return new LayoutProjectionOutcome(passes, totalChanged, changedLastPass, converged, needsReflow);
    }
}
