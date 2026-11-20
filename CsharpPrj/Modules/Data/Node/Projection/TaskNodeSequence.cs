using System;
using System.Collections.Generic;

namespace Modules.Node.Projection;

/// <summary>
/// task→node 成员顺序解析（唯一实现，纯函数）。
/// <para>成员真源 = 调用方给出的成员键（来自 task→node 边）；顺序提示 = 任务记录的有序列表
/// （<c>AgentTaskRecord.RelatedNodes</c> 的列表位置）。提示只负责排序，不增删成员。</para>
/// <para>规则：提示命中者按提示下标升序；未命中者排在其后，按 <see cref="NodeKeyOrdinalComparer"/> 升序
/// （与历史行为逐字一致）；提示里不属于成员的键计入 <see cref="TaskNodeSequenceResult.IgnoredHints"/>。</para>
/// <para>确定性：无 RNG、无时钟、不依赖字典迭代顺序；同一输入必得同一输出；幂等。</para>
/// </summary>
public static class TaskNodeSequence
{
    /// <summary>
    /// 解析顺序；<paramref name="orderHints"/> 为 null/空 ⇒ 全部视为未定序，结果与纯键序一致。
    /// </summary>
    public static TaskNodeSequenceResult Apply(
        IReadOnlyList<string> memberKeys,
        IReadOnlyList<string>? orderHints)
    {
        ArgumentNullException.ThrowIfNull(memberKeys);

        var hints = BuildHintIndex(orderHints, out int duplicateHints);

        var members = new List<string>(memberKeys.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int duplicateMembers = 0, invalidMembers = 0;
        foreach (var key in memberKeys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                invalidMembers++;
                continue;
            }

            if (!seen.Add(key))
            {
                duplicateMembers++;
                continue;
            }

            members.Add(key);
        }

        int unranked = 0;
        foreach (var key in members)
            if (!hints.ContainsKey(key)) unranked++;

        members.Sort(new MemberComparer(hints));

        int ignoredHints = 0;
        foreach (var hint in hints.Keys)
            if (!seen.Contains(hint)) ignoredHints++;

        return new TaskNodeSequenceResult(
            members,
            UnrankedCount: unranked,
            IgnoredHints: ignoredHints,
            DuplicateHints: duplicateHints,
            DuplicateMembers: duplicateMembers,
            InvalidMembers: invalidMembers);
    }

    /// <summary>
    /// 顺序提示的追加（挂载用）：保留现有顺序，去重后按 <paramref name="additions"/> 顺序追加未出现者。
    /// <para>纯函数：只改提示列表，不碰成员集合；空/空白键忽略。</para>
    /// </summary>
    public static IReadOnlyList<string> AppendHints(
        IReadOnlyList<string>? current, IReadOnlyList<string>? additions)
    {
        var result = new List<string>((current?.Count ?? 0) + (additions?.Count ?? 0));
        var seen = new HashSet<string>(StringComparer.Ordinal);

        AppendUnique(current);
        AppendUnique(additions);
        return result;

        void AppendUnique(IReadOnlyList<string>? keys)
        {
            if (keys is null) return;
            foreach (var key in keys)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (seen.Add(key)) result.Add(key);
            }
        }
    }

    /// <summary>顺序提示的移除（卸载用）：其余元素的相对顺序不变。</summary>
    public static IReadOnlyList<string> RemoveHints(
        IReadOnlyList<string>? current, IReadOnlyList<string>? removals)
    {
        if (current is null || current.Count == 0) return Array.Empty<string>();
        if (removals is null || removals.Count == 0) return current;

        var remove = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in removals)
            if (!string.IsNullOrWhiteSpace(key)) remove.Add(key);

        var result = new List<string>(current.Count);
        foreach (var key in current)
            if (!string.IsNullOrWhiteSpace(key) && !remove.Contains(key)) result.Add(key);
        return result;
    }

    /// <summary>提示索引：同键重复只记首次下标，重复次数单独计数（不静默吞掉）。</summary>
    private static Dictionary<string, int> BuildHintIndex(
        IReadOnlyList<string>? orderHints, out int duplicateHints)
    {
        duplicateHints = 0;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        if (orderHints is null) return index;

        for (int i = 0; i < orderHints.Count; i++)
        {
            var key = orderHints[i];
            if (string.IsNullOrWhiteSpace(key)) continue;
            if (!index.TryAdd(key, i)) duplicateHints++;
        }

        return index;
    }

    /// <summary>排序键：提示下标优先；无提示者整体置后，再按键序；同提示下标按键序兜底。</summary>
    private sealed class MemberComparer : IComparer<string>
    {
        private readonly Dictionary<string, int> _hints;
        private readonly IComparer<string> _keyOrder = NodeKeyOrdinalComparer.Instance;

        public MemberComparer(Dictionary<string, int> hints) => _hints = hints;

        public int Compare(string? left, string? right)
        {
            if (ReferenceEquals(left, right)) return 0;
            if (left is null) return -1;
            if (right is null) return 1;

            bool hasLeft = _hints.TryGetValue(left, out int leftIndex);
            bool hasRight = _hints.TryGetValue(right, out int rightIndex);

            if (hasLeft && hasRight)
            {
                int byHint = leftIndex.CompareTo(rightIndex);
                return byHint != 0 ? byHint : _keyOrder.Compare(left, right);
            }

            if (hasLeft) return -1;
            if (hasRight) return 1;
            return _keyOrder.Compare(left, right);
        }
    }
}

/// <summary>
/// 顺序解析结果：有序成员 + 可对账的降级计数（未定序 / 忽略提示 / 重复 / 非法键）。
/// <para>计数用于「禁静默降级」：消费方必须把未定序暴露到诊断，而不是当成 0。</para>
/// </summary>
public readonly record struct TaskNodeSequenceResult(
    IReadOnlyList<string> OrderedKeys,
    int UnrankedCount,
    int IgnoredHints,
    int DuplicateHints,
    int DuplicateMembers,
    int InvalidMembers = 0);
