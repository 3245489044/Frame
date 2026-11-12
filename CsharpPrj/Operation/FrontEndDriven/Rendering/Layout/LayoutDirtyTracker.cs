#nullable enable

using System;
using System.Collections.Generic;
using ECS.Core;
using ECS.Components;
using FrontEndDriven.ECS.Components;
using TConfig.ECS;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>脏块（一次重排实际需要触及的实体集合 + 需要重算兄弟分配的父集合）。</summary>
internal sealed class LayoutDirtyBlock
{
    internal static readonly LayoutDirtyBlock Empty =
        new(string.Empty, Array.Empty<Entity>(), new HashSet<Entity>());

    internal LayoutDirtyBlock(
        string scope,
        IReadOnlyList<Entity> entities,
        HashSet<Entity> parents,
        IReadOnlyDictionary<Entity, long>? inputHashes = null)
    {
        Scope = scope;
        Entities = entities;
        Parents = parents;
        InputHashes = inputHashes;
    }

    internal string Scope { get; }

    /// <summary>脏块内的布局候选（有序：索引枚举序，父先子后由收敛循环保证）。</summary>
    internal IReadOnlyList<Entity> Entities { get; }

    /// <summary>需要重算「比例 + 最小像素」分配的父实体集合（只含脏块相关父）。</summary>
    internal HashSet<Entity> Parents { get; }

    /// <summary>
    /// 判定期已算出的声明输入指纹（实体 → hash），供结算成功时直接写入基准戳，
    /// 不再在 WriteBasisStamp 里对同一实体二次计算（判据与写入共用同一来源）。
    /// 仅含本次实际参与判定的实体；Pending 直通实体与扩展出的子孙无条目。
    /// </summary>
    internal IReadOnlyDictionary<Entity, long>? InputHashes { get; }

    internal bool IsEmpty => Entities.Count == 0;
}

/// <summary>单次布局工作的度量（诊断/取证：脏块大小、趟数、枚举扫描量、是否收敛）。</summary>
internal readonly record struct LayoutWorkStats(
    int DirtyEntities,
    int Passes,
    bool Converged,
    int RemainingPending,
    int ReconcileScans,
    int ComputeAttempts,
    int ReportScans)
{
    internal static readonly LayoutWorkStats Empty = new(0, 0, true, 0, 0, 0, 0);
}

/// <summary>单次投影的度量（诊断/取证：遍数、目标数、变更数、是否收敛）。</summary>
internal readonly record struct LayoutProjectionStats(
    int Passes,
    int Targets,
    int Splitters,
    int TotalChanged,
    int ChangedLastPass,
    bool Converged)
{
    internal static readonly LayoutProjectionStats Empty = new(0, 0, 0, 0, 0, true);
}

/// <summary>
/// 脏块判定唯一真源。
/// <para>脏 = 无基准戳 ∨ 基准戳与当前解析基准不符 ∨ 声明输入指纹变化 ∨ 显式 Pending。</para>
/// <para>扩展 = 脏实体 → 其子孙（父尺寸变化向下传导）+ 同父兄弟组（行带最小宽重分配横向传导）。
/// 扩展后只保留本 scope 的布局候选，跨 scope 零误伤。</para>
/// </summary>
internal sealed class LayoutDirtyTracker
{
    private const long FnvOffset = 1469598103934665603L;
    private const long FnvPrime = 1099511628211L;

    private readonly EntityManager _entityManager;
    private readonly LayoutCandidateIndex _index;
    private readonly LayoutBasisReader _basis;

    internal LayoutDirtyTracker(
        EntityManager entityManager,
        LayoutCandidateIndex index,
        LayoutBasisReader basis)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _basis = basis ?? throw new ArgumentNullException(nameof(basis));
    }

    internal LayoutDirtyBlock Build(string scope)
    {
        var candidates = _index.CandidatesInScope(scope);
        if (candidates.Count == 0)
            return LayoutDirtyBlock.Empty;

        var visited = new HashSet<Entity>();
        var stack = new Stack<Entity>();

        var inputHashes = new Dictionary<Entity, long>();
        foreach (var entity in candidates)
        {
            if (_entityManager.HasComponent<PendingLayoutComponent>(entity))
            {
                if (visited.Add(entity))
                    stack.Push(entity);
                continue;
            }

            // 指纹只算一次：判定用的是它，结算成功写基准戳也复用它（不再二次计算同一实体）。
            long inputHash = ComputeInputHash(_entityManager, entity);
            if (InputsChanged(entity, inputHash))
            {
                inputHashes[entity] = inputHash;
                if (visited.Add(entity))
                    stack.Push(entity);
            }
        }

        if (stack.Count == 0)
            return LayoutDirtyBlock.Empty;

        // 脏块扩展：子孙（纵向）+ 同父兄弟组（横向），穿透非布局候选的中间节点。
        while (stack.Count > 0)
        {
            var node = stack.Pop();

            foreach (var child in _index.ChildrenOf(node))
            {
                if (visited.Add(child))
                    stack.Push(child);
            }

            if (_entityManager.TryGetComponent<ParentEntityComponent>(node, out var parentComp)
                && parentComp.ParentEntity.IsValid)
            {
                foreach (var sibling in _index.ChildrenOf(parentComp.ParentEntity))
                {
                    if (visited.Add(sibling))
                        stack.Push(sibling);
                }
            }
        }

        var dirty = new List<Entity>();
        foreach (var entity in candidates)
        {
            if (visited.Contains(entity))
                dirty.Add(entity);
        }

        if (dirty.Count == 0)
            return LayoutDirtyBlock.Empty;

        var parents = new HashSet<Entity>();
        foreach (var entity in dirty)
        {
            if (_index.ChildrenOf(entity).Count > 0)
                parents.Add(entity);
            if (_entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parentComp)
                && parentComp.ParentEntity.IsValid)
                parents.Add(parentComp.ParentEntity);
        }

        return new LayoutDirtyBlock(scope, dirty, parents, inputHashes);
    }

    private bool InputsChanged(Entity entity, long inputHash)
    {
        if (!_entityManager.TryGetComponent<LayoutBasisStampComponent>(entity, out var stamp))
            return true;

        if (stamp.InputHash != inputHash)
            return true;

        if (!_basis.TryGetParentContainerSize(entity,
            out int parentLeft, out int parentTop, out int parentWidth, out int parentHeight))
        {
            return true;
        }

        if (stamp.ParentLeft != parentLeft
            || stamp.ParentTop != parentTop
            || stamp.ParentWidth != parentWidth
            || stamp.ParentHeight != parentHeight)
        {
            return true;
        }

        return LayoutQuery.IsFixedPixels(_entityManager, entity)
            && stamp.DeviceDpi != _basis.ResolveDeviceDpi(entity);
    }

    /// <summary>声明输入指纹（唯一实现）：比例/像素/分割比/意图/父实体/scope。</summary>
    internal static long ComputeInputHash(EntityManager entityManager, Entity entity)
    {
        unchecked
        {
            long h = FnvOffset;

            if (entityManager.TryGetComponent<ScopeComponent>(entity, out var scope) && scope.Scope != null)
            {
                foreach (char c in scope.Scope)
                    h = (h ^ c) * FnvPrime;
            }

            if (entityManager.TryGetComponent<ParentEntityComponent>(entity, out var parent))
            {
                h = (h ^ parent.ParentEntity.Id) * FnvPrime;
                h = (h ^ parent.ParentEntity.Version) * FnvPrime;

                // 父级排布规则（LY2/LY4）：规则或密度档变化必须让全部子项失效（否则"切档没反应"）。
                if (parent.ParentEntity.IsValid
                    && entityManager.TryGetComponent<LayoutStackComponent>(parent.ParentEntity, out var stackRule))
                {
                    h = (h ^ (int)stackRule.Axis) * FnvPrime;
                    h = (h ^ stackRule.GapStep) * FnvPrime;
                    h = (h ^ (int)stackRule.Align) * FnvPrime;
                    h = (h ^ (int)stackRule.Justify) * FnvPrime;
                    h = (h ^ (int)stackRule.Density) * FnvPrime;
                }
            }

            if (entityManager.TryGetComponent<ProportionalLayoutComponent>(entity, out var prop))
            {
                h = (h ^ BitConverter.SingleToInt32Bits(prop.Left)) * FnvPrime;
                h = (h ^ BitConverter.SingleToInt32Bits(prop.Top)) * FnvPrime;
                h = (h ^ BitConverter.SingleToInt32Bits(prop.Width)) * FnvPrime;
                h = (h ^ BitConverter.SingleToInt32Bits(prop.Height)) * FnvPrime;
                h = (h ^ prop.MinWidthDip) * FnvPrime;
                h = (h ^ prop.MinHeightDip) * FnvPrime;
                h = (h ^ prop.ShrinkPriority) * FnvPrime;
                h = (h ^ prop.GrowPriority) * FnvPrime;
            }

            if (entityManager.TryGetComponent<PixelLayoutComponent>(entity, out var pixel))
            {
                h = (h ^ pixel.Left) * FnvPrime;
                h = (h ^ pixel.Top) * FnvPrime;
                h = (h ^ pixel.Width) * FnvPrime;
                h = (h ^ pixel.Height) * FnvPrime;
                h = (h ^ pixel.Unit) * FnvPrime;
                h = (h ^ (pixel.IsFixed ? 1 : 0)) * FnvPrime;
            }

            if (entityManager.TryGetComponent<SplitterRatioComponent>(entity, out var ratio))
                h = (h ^ BitConverter.DoubleToInt64Bits(ratio.Ratio)) * FnvPrime;

            if (entityManager.TryGetComponent<LayoutIntentComponent>(entity, out var intent))
            {
                h = MixString(h, intent.Intent);
                h = MixString(h, intent.Dock);
                h = MixString(h, intent.Anchor);
            }

            if (entityManager.HasComponent<SplitterPanelComponent>(entity))
                h = (h ^ 1) * FnvPrime;

            return h;
        }
    }

    private static long MixString(long hash, string? value)
    {
        unchecked
        {
            if (string.IsNullOrEmpty(value))
                return (hash ^ int.MinValue) * FnvPrime;

            foreach (char c in value)
                hash = (hash ^ c) * FnvPrime;
            return hash;
        }
    }
}
