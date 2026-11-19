#nullable enable

using System;
using System.Collections.Generic;
using Modules.Frameworks.LayoutKernel.Scheduling;

namespace Modules.Frameworks.LayoutKernel.Solving;

/// <summary>单节点结算结果（计算 / 基准未就绪 / 尺寸是否变化）。</summary>
public readonly record struct LayoutComputeOutcome(bool Computed, bool BlockedByBasis, bool SizeChanged)
{
    public static readonly LayoutComputeOutcome NotComputed = new(false, false, false);
    public static readonly LayoutComputeOutcome Blocked = new(false, true, false);
    public static LayoutComputeOutcome Succeeded(bool sizeChanged) => new(true, false, sizeChanged);
}

/// <summary>一趟收敛的度量（趟数 / 是否收敛 / 初始待算 / 剩余 / 计算与扫描次数）。</summary>
public readonly record struct LayoutPassOutcome(
    int Passes,
    bool Converged,
    int InitialPendingCount,
    int RemainingPending,
    int ComputeAttempts,
    int ReconcileScans);

/// <summary>
/// 结算趟循环骨架：本趟零产出即收敛；到上限仍有产出 = 未收敛（由调用方显式上报，不留给下一拍）。
/// <para>域逻辑（分配重算 / 单节点结算 / 基准补偿再入队）由调用方回调提供，内核只保证循环语义单源。</para>
/// </summary>
public sealed class LayoutPassRunner<TNode>
    where TNode : struct, IEquatable<TNode>
{
    /// <summary>
    /// 执行收敛趟循环。
    /// </summary>
    /// <param name="pending">待结算集合（本方法会就地移除已结算节点）。</param>
    /// <param name="generation">本趟代次（写入结算结果用于"是否本趟产物"判定）。</param>
    /// <param name="reconcile">分配重算回调：返回本次扫描的子节点数。</param>
    /// <param name="compute">单节点结算回调。</param>
    /// <param name="afterPass">每趟结束回调：本趟尺寸变化的节点（用于把按旧父基准结算的直接子再入队）。</param>
    public LayoutPassOutcome Run(
        HashSet<TNode> pending,
        long generation,
        Func<HashSet<TNode>, long, int> reconcile,
        Func<TNode, long, LayoutComputeOutcome> compute,
        Action<HashSet<TNode>, IReadOnlyList<TNode>> afterPass)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(reconcile);
        ArgumentNullException.ThrowIfNull(compute);
        ArgumentNullException.ThrowIfNull(afterPass);

        int passes = 0;
        int reconcileScans = 0;
        int computeAttempts = 0;
        bool converged = false;
        var resized = new List<TNode>();
        int initialPendingCount = pending.Count;

        for (; passes < LayoutConvergencePolicy.MaxLayoutPasses; passes++)
        {
            // 待算集合已空 = 本趟必然零产出，不再空跑一次兄弟组重算。
            if (pending.Count == 0)
            {
                converged = true;
                break;
            }

            reconcileScans += reconcile(pending, generation);

            bool anyComputedThisPass = false;
            resized.Clear();
            foreach (var node in new List<TNode>(pending))
            {
                computeAttempts++;
                var outcome = compute(node, generation);
                if (outcome.Computed)
                {
                    anyComputedThisPass = true;
                    pending.Remove(node);
                    if (outcome.SizeChanged)
                        resized.Add(node);
                }
            }

            if (anyComputedThisPass && resized.Count > 0)
                afterPass(pending, resized);

            if (!anyComputedThisPass)
            {
                converged = true;
                break;
            }
        }

        return new LayoutPassOutcome(passes, converged, initialPendingCount, pending.Count, computeAttempts, reconcileScans);
    }
}
