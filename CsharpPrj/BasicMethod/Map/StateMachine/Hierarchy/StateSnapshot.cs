using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.StateMachine.Hierarchy
{
    /// <summary>不可变层级快照：root→leaf 路径 + 区域 + 历史 + 单调序列。</summary>
    public sealed record StateSnapshot(
        StateId Root,
        IReadOnlyList<StateId> Path,
        IReadOnlyDictionary<string, StateSnapshot> Regions,
        IReadOnlyDictionary<string, StateId> History,
        long Sequence,
        StateEvent? LastEvent,
        bool IsTerminal = false,
        string? LastError = null)
    {
        public static StateSnapshot Empty(StateId root)
            => new(root, Array.Empty<StateId>(), new Dictionary<string, StateSnapshot>(),
                new Dictionary<string, StateId>(), 0, null);

        /// <summary>当前叶子状态。</summary>
        public StateId Leaf => Path.Count == 0 ? Root : Path[^1];

        /// <summary>路径中是否包含该状态（含其后代判断由调用方用 Name 前缀完成）。</summary>
        public bool IsIn(StateId state)
            => Path.Any(p => string.Equals(p.Name, state.Name, StringComparison.Ordinal));

        /// <summary>路径中是否存在位于该复合态下的状态。</summary>
        public bool IsUnder(StateId composite)
            => Path.Any(p => p.IsSelfOrDescendantOf(composite));

        /// <summary>区域快照（缺失 ⇒ null，不伪造）。</summary>
        public StateSnapshot? Region(string id)
            => Regions.TryGetValue(id, out var snapshot) ? snapshot : null;

        /// <summary>区域在飞子机数（动态区域按 key 计数；静态区域 = 1）。</summary>
        public int RegionChildCount(string id)
            => Regions.TryGetValue(id, out var region) ? region.Regions.Count : 0;
    }
}
