#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using ECS.Core;
using ECS.Components;
using FrontEndDriven.ECS.Components;
using TConfig.ECS;
using TConfig.ECS.Components;

namespace FrontEndDriven.ControlRender.Layout;

/// <summary>
/// 布局候选/父子索引（脏块与投影的成员唯一真源）。
/// <para>成员口径与 LayoutSystem 的候选集完全一致：比例布局 ∨ dock=Fill ∨ 定点布局。</para>
/// <para>只对「成员相关组件」的增删改与实体销毁失效（<see cref="MembershipTypes"/>）；
/// 布局自身写回（ComputedLayout/ContainerSize/Pending/Applied/Allocation/Projected/Stamp）不失效，
/// 否则「重排写回即失效」会让索引退化成每拍全量枚举。</para>
/// <para>重建 = 一次全局枚举（可摊销）；命中 = 零枚举。先前每趟重排都重复枚举三组 GetEntities 的成本由此消除。</para>
/// </summary>
internal sealed class LayoutCandidateIndex
{
    private static readonly HashSet<Type> MembershipTypes = new()
    {
        typeof(ProportionalLayoutComponent),
        typeof(PixelLayoutComponent),
        typeof(LayoutIntentComponent),
        typeof(SplitterPanelComponent),
        typeof(SplitterRatioComponent),
        typeof(ScopeComponent),
        typeof(ParentEntityComponent),
        typeof(ControlTypeComponent),
    };

    private readonly EntityManager _entityManager;
    private readonly object _gate = new();

    private readonly List<Entity> _all = new();
    private readonly Dictionary<string, List<Entity>> _byScope = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entity>> _splittersByScope = new(StringComparer.Ordinal);
    private readonly Dictionary<Entity, List<Entity>> _children = new();

    private int _version;
    private int _builtVersion = -1;

    internal LayoutCandidateIndex(EntityManager entityManager)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        entityManager.ComponentAdded += OnComponentStructureChanged;
        entityManager.ComponentRemoved += OnComponentStructureChanged;
        entityManager.ComponentUpdated += OnComponentUpdated;
        entityManager.EntityDestroyed += OnEntityDestroyed;
    }

    /// <summary>索引重建设次数（诊断/取证：全量枚举次数）。</summary>
    internal int BuildCount { get; private set; }

    internal int Version => Volatile.Read(ref _version);

    private void OnComponentStructureChanged(Entity _, Type type)
    {
        // 事件在 EntityManager 写锁内同步触发：此处只递增版本号，绝不回调 EntityManager（避免重入）。
        if (MembershipTypes.Contains(type))
            Interlocked.Increment(ref _version);
    }

    private void OnComponentUpdated(Entity _, Type type, object? oldValue, object? newValue)
    {
        // MembershipTypes 的 Set/AddOrSet 一律保守失效（含同值更新）；
        // Computed/Pending/Stamp 等高频布局写回不在集合内，不会造成每拍重建。
        if (MembershipTypes.Contains(type))
            Interlocked.Increment(ref _version);
    }

    private void OnEntityDestroyed(Entity _) => Interlocked.Increment(ref _version);

    internal IReadOnlyList<Entity> AllCandidates
    {
        get
        {
            EnsureBuilt();
            return _all;
        }
    }

    internal IReadOnlyList<Entity> CandidatesInScope(string scope)
    {
        EnsureBuilt();
        return _byScope.TryGetValue(scope, out var list) ? list : Array.Empty<Entity>();
    }

    internal IReadOnlyList<Entity> SplittersInScope(string scope)
    {
        EnsureBuilt();
        return _splittersByScope.TryGetValue(scope, out var list) ? list : Array.Empty<Entity>();
    }

    /// <summary>父实体的直接子实体（含非布局候选，保证脏块沿树向下穿透中间节点）。</summary>
    internal IReadOnlyList<Entity> ChildrenOf(Entity parent)
    {
        EnsureBuilt();
        return _children.TryGetValue(parent, out var list) ? list : Array.Empty<Entity>();
    }

    private void EnsureBuilt()
    {
        int version = Volatile.Read(ref _version);
        if (version == _builtVersion)
            return;

        lock (_gate)
        {
            version = Volatile.Read(ref _version);
            if (version == _builtVersion)
                return;

            Build();
            _builtVersion = version;
        }
    }

    private void Build()
    {
        _all.Clear();
        _byScope.Clear();
        _splittersByScope.Clear();
        _children.Clear();

        var seen = new HashSet<Entity>();
        foreach (var entity in _entityManager.GetEntities<ProportionalLayoutComponent>())
            AddCandidate(entity, seen);

        foreach (var entity in _entityManager.GetEntities<LayoutIntentComponent>())
        {
            if (LayoutQuery.IsFillDock(_entityManager, entity))
                AddCandidate(entity, seen);
        }

        foreach (var entity in _entityManager.GetEntities<PixelLayoutComponent>())
        {
            if (LayoutQuery.IsFixedPixels(_entityManager, entity))
                AddCandidate(entity, seen);
        }

        foreach (var entity in _entityManager.GetEntities<SplitterRatioComponent>())
        {
            if (TryScopeOf(entity, out var scope))
                AddTo(_splittersByScope, scope, entity);
        }

        foreach (var entity in _entityManager.GetEntities<ParentEntityComponent>())
        {
            var parent = _entityManager.GetComponent<ParentEntityComponent>(entity).ParentEntity;
            if (!parent.IsValid)
                continue;

            if (!_children.TryGetValue(parent, out var children))
                _children[parent] = children = new List<Entity>();
            children.Add(entity);
        }

        BuildCount++;
    }

    private void AddCandidate(Entity entity, HashSet<Entity> seen)
    {
        if (!seen.Add(entity))
            return;

        _all.Add(entity);
        if (TryScopeOf(entity, out var scope))
            AddTo(_byScope, scope, entity);
    }

    private bool TryScopeOf(Entity entity, out string scope)
    {
        if (_entityManager.TryGetComponent<ScopeComponent>(entity, out var scopeComp)
            && !string.IsNullOrEmpty(scopeComp.Scope))
        {
            scope = scopeComp.Scope;
            return true;
        }

        scope = string.Empty;
        return false;
    }

    private static void AddTo(Dictionary<string, List<Entity>> map, string key, Entity entity)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = new List<Entity>();
        list.Add(entity);
    }
}
