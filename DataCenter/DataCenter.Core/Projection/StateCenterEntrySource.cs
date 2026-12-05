using DataCenter.Abstractions.Cells;
using DataCenter.Protocol.Projection;
using Operation.StateBlock.Core;
using Share.StateManagement;

namespace Operation.StateBlock.Projection;

/// <summary>
/// 状态枚举接缝的默认实现 —— 从 <see cref="StateCenter"/> 的端口真源（根单元 + 各 scope 分区子单元）
/// 读出分层条目；只读，不创建 scope（查询不产生副作用）。
/// </summary>
public sealed class StateCenterEntrySource : IStateEntrySource
{
    private static readonly DataTier[] AllTiers = [DataTier.Config, DataTier.Session, DataTier.Transient];

    private readonly IDataCell _root;
    private readonly IStateManager _manager;

    public StateCenterEntrySource(StateCenter center)
    {
        ArgumentNullException.ThrowIfNull(center);
        _root = center.Root;
        _manager = center;
    }

    /// <summary>
    /// 枚举结果按物理来源携带优先级：0 = 根全键，1 = scope 内完整三段键，2 = scope 裸键。
    /// 显式规范坐标优先于从物理分区推断的坐标；重复项仍计入 duplicateKeys，不静默丢数据。
    /// </summary>
    internal readonly record struct SourcedEntry(StateEntry Entry, int Priority);

    private readonly record struct RootCoordinate(string Scope, string Key, DataTier Tier);

    public StateEntryScan Enumerate(string? scope)
    {
        var entries = EnumerateSourced(scope, out var unparsed);
        return new StateEntryScan(entries.Select(static e => e.Entry).ToArray(), unparsed);
    }

    internal List<SourcedEntry> EnumerateSourced(string? requestedScope, out int unparsed)
    {
        var entries = new List<SourcedEntry>();
        var rootNamespaces = new Dictionary<RootCoordinate, HashSet<string>>();
        unparsed = 0;

        // 先收集根全键坐标：scope 裸键没有 namespace，需借同坐标根条目确定业务域。
        CollectRoot(_root, entries, rootNamespaces, ref unparsed);

        // scope 过滤在条目级进行（不靠选单元），与既有 IStateEntrySource 契约一致。
        foreach (var name in _manager.GetScopeNames())
        {
            if (_manager.GetScope(name) is StateStore store)
                CollectScope(store.DataCell, name, rootNamespaces, entries, ref unparsed);
        }

        if (string.IsNullOrWhiteSpace(requestedScope))
            return entries;

        // 根全键、scope 完整键和裸键最终都以解析出的逻辑 scope 过滤。
        return entries
            .Where(e => string.Equals(e.Entry.Scope, requestedScope, StringComparison.Ordinal))
            .ToList();
    }

    private static void CollectRoot(
        IDataCell cell,
        List<SourcedEntry> sink,
        Dictionary<RootCoordinate, HashSet<string>> rootNamespaces,
        ref int unparsed)
    {
        foreach (var tier in AllTiers)
        {
            foreach (var raw in cell.GetEntries(tier))
            {
                if (IsObjectKey(raw.Key) || !TryParseFull(tier, raw, out var parsed))
                {
                    unparsed++;
                    continue;
                }

                sink.Add(new SourcedEntry(parsed, 0));
                var coordinate = new RootCoordinate(parsed.Scope, parsed.Key, parsed.Tier);
                if (!rootNamespaces.TryGetValue(coordinate, out var namespaces))
                {
                    namespaces = new HashSet<string>(StringComparer.Ordinal);
                    rootNamespaces.Add(coordinate, namespaces);
                }
                namespaces.Add(parsed.Namespace);
            }
        }
    }

    private static void CollectScope(
        IDataCell cell,
        string physicalScope,
        IReadOnlyDictionary<RootCoordinate, HashSet<string>> rootNamespaces,
        List<SourcedEntry> sink,
        ref int unparsed)
    {
        foreach (var tier in AllTiers)
        {
            foreach (var raw in cell.GetEntries(tier))
            {
                // 对象 KV 是存储实现细节，不是业务状态节点；继续按不可解析缺口报告。
                if (IsObjectKey(raw.Key))
                {
                    unparsed++;
                    continue;
                }

                if (TryParseFull(tier, raw, out var full))
                {
                    // 完整键保留显式坐标；若它与根全键同 URI，由投影器按来源优先级处理竞争。
                    sink.Add(new SourcedEntry(full, 1));
                    continue;
                }

                // scope store 的普通字符串 KV / 事务可写裸键：物理 scope 已确定。
                // namespace 优先继承同 scope/key/tier 的根坐标；多个根命名空间时按 Ordinal 取首个，
                // 保证可重复且与其中一个根条目形成同 URI 竞争（根优先，duplicateKeys 可见）。
                // 完全没有根坐标时使用显式通用域，不把真实键静默丢弃。
                var ns = StateUriMapper.ScopeBareKeyNamespace;
                var coordinate = new RootCoordinate(physicalScope, raw.Key, tier);
                if (rootNamespaces.TryGetValue(coordinate, out var namespaces))
                    ns = namespaces.OrderBy(static value => value, StringComparer.Ordinal).First();

                sink.Add(new SourcedEntry(
                    new StateEntry(ns, physicalScope, raw.Key, tier, raw.Value),
                    2));
            }
        }
    }

    private static bool IsObjectKey(string key)
        => key.StartsWith(StateStore.ObjectKeyPrefix, StringComparison.Ordinal);

    private static bool TryParseFull(
        DataTier tier, KeyValuePair<string, object?> raw, out StateEntry entry)
    {
        if (StateUriMapper.TrySplitFullKey(raw.Key, out var ns, out var scope, out var key))
        {
            entry = new StateEntry(ns, scope, key, tier, raw.Value);
            return true;
        }

        entry = default;
        return false;
    }
}
