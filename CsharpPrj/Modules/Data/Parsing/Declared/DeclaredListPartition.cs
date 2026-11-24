#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Parsing.Declared;

/// <summary>
/// 声明列表分区（一条声明行）：容器键 + 字段集 + 选择/编辑模式 + 未命中出口由调用方决定。
/// <para>零领域词：<see cref="Group"/>（层级）/ <see cref="Source"/> 只作字符串透传，不解释语义。</para>
/// </summary>
/// <param name="Key">分区主键（同目录内唯一）。</param>
/// <param name="Group">层级/分组键（同组内 ref/live 各至多一条由调用方判定）。</param>
/// <param name="Kind">形态（ref|live）。</param>
/// <param name="Source">来源键（非共享来源须唯一）。</param>
/// <param name="Edge">边键（引用位语义，可空）。</param>
/// <param name="Placement">放置键（运行位语义，可空）。</param>
/// <param name="Select">选择模式（whole|item）。</param>
/// <param name="Edit">编辑模式（none|item）。</param>
/// <param name="Region">区域键。</param>
/// <param name="Order">呈现序（升序）。</param>
/// <param name="Expanded">默认展开态（可空）。</param>
/// <param name="TitleLoc">标题 loc（可空）。</param>
/// <param name="EmptyLoc">空态 loc（可空）。</param>
public sealed record DeclaredListPartition(
    string Key,
    string Group,
    string Kind,
    string Source,
    string? Edge,
    string? Placement,
    string Select,
    string Edit,
    string Region,
    int Order,
    string? Expanded,
    string? TitleLoc,
    string? EmptyLoc)
{
    /// <summary>引用位（整体选择、不可编辑）。</summary>
    public bool IsRef => string.Equals(Kind, "ref", StringComparison.Ordinal);

    /// <summary>运行位（条目可编辑）。</summary>
    public bool IsLive => string.Equals(Kind, "live", StringComparison.Ordinal);

    /// <summary>可手改（结构事实：edit=item）。</summary>
    public bool CanEdit => string.Equals(Edit, "item", StringComparison.Ordinal);
}

/// <summary>声明列表目录的结构性失败（携带受控码，调用方映射自身错误码）。</summary>
public sealed class DeclaredPartitionException : InvalidOperationException
{
    public DeclaredPartitionException(string code, string? detail = null)
        : base(code + (string.IsNullOrEmpty(detail) ? string.Empty : ":" + detail))
    {
        Code = code;
        Detail = detail;
    }

    /// <summary>受控码：duplicate-key / duplicate-source / empty。</summary>
    public string Code { get; }

    /// <summary>细节（重复键/来源值）。</summary>
    public string? Detail { get; }
}

/// <summary>
/// 声明列表目录（唯一实现）：主键唯一 ∧ 非共享来源唯一 ∧ 非空，按 <see cref="DeclaredListPartition.Order"/> 排序。
/// <para>未命中出口：<see cref="Find"/> 返回 null（调用方显式给空因/拒绝，禁静默默认）。</para>
/// </summary>
public sealed class DeclaredListPartitionCatalog
{
    private readonly IReadOnlyList<DeclaredListPartition> _all;
    private readonly IReadOnlyDictionary<string, DeclaredListPartition> _byKey;

    private DeclaredListPartitionCatalog(
        IReadOnlyList<DeclaredListPartition> all,
        IReadOnlyDictionary<string, DeclaredListPartition> byKey)
    {
        _all = all;
        _byKey = byKey;
    }

    /// <summary>全部行（序 = Order 升序，次键 = Key 序）。</summary>
    public IReadOnlyList<DeclaredListPartition> All => _all;

    /// <summary>从声明行构造目录（结构非法 ⇒ <see cref="DeclaredPartitionException"/>）。</summary>
    /// <param name="rows">声明行。</param>
    /// <param name="sharedSource">来源是否允许多分区共享（缺省 = <see cref="IsSharedSource"/>）。</param>
    public static DeclaredListPartitionCatalog From(
        IEnumerable<DeclaredListPartition> rows, Func<string, bool>? sharedSource = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var isShared = sharedSource ?? IsSharedSource;

        var byKey = new Dictionary<string, DeclaredListPartition>(StringComparer.Ordinal);
        var bySource = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (string.IsNullOrWhiteSpace(row.Key)) throw new DeclaredPartitionException("key-required");
            if (!byKey.TryAdd(row.Key, row)) throw new DeclaredPartitionException("duplicate-key", row.Key);
            if (!isShared(row.Source ?? string.Empty) && !bySource.TryAdd(row.Source, row.Key))
                throw new DeclaredPartitionException("duplicate-source", row.Source);
        }

        if (byKey.Count == 0) throw new DeclaredPartitionException("empty");

        var ordered = byKey.Values
            .OrderBy(static p => p.Order)
            .ThenBy(static p => p.Key, StringComparer.Ordinal)
            .ToList();
        return new DeclaredListPartitionCatalog(ordered, byKey);
    }

    /// <summary>按主键取分区（未登记 ⇒ null）。</summary>
    public DeclaredListPartition? ByKey(string? key)
        => key is not null && _byKey.TryGetValue(key, out var row) ? row : null;

    /// <summary>按分组 + 形态取首个分区（未命中 ⇒ null；禁猜）。</summary>
    public DeclaredListPartition? Find(string group, bool isRef)
    {
        foreach (var row in _all)
        {
            if (row.IsRef != isRef) continue;
            if (!string.Equals(row.Group, group, StringComparison.Ordinal)) continue;
            return row;
        }

        return null;
    }

    /// <summary>按主键取分组（未登记 ⇒ null）。</summary>
    public string? GroupOf(string key) => ByKey(key)?.Group;

    /// <summary>共享来源判定（缺省口径：<c>readmodel:</c> 前缀可共享，其余须唯一）。</summary>
    public static bool IsSharedSource(string source)
        => source is not null && source.StartsWith("readmodel:", StringComparison.Ordinal);
}
