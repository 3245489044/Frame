#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Leveling;

/// <summary>
/// 代码/状态/运行时的保护级别（**声明面可定义的多层**；秩越高越内核）。
/// <para>内置三级（未声明 <c>levels</c> 时的缺省，向后兼容）：
/// <see cref="Core"/>=2 &gt; <see cref="SemiCore"/>=1 &gt; <see cref="Other"/>=0。</para>
/// <para>声明面可经 <c>levels</c> 定义任意层；级别名 ↔ 秩的唯一解析表是 <see cref="LevelTable"/>。
/// 层数不是闭集，但**每份声明必须自陈其层表**（禁隐式新增级别名）。</para>
/// <para>两条正交判据：</para>
/// <list type="bullet">
/// <item>引用方向：代码可依赖同级或更高秩（更内核）级别，反向依赖默认拒绝；</item>
/// <item>调用权限：调用方秩必须 ≥ 被调用面要求秩。</item>
/// </list>
/// </summary>
/// <param name="Name">级别名（声明面唯一写法，大小写不敏感解析）。</param>
/// <param name="Rank">权限秩：数值越大越内核、保护越强。</param>
public readonly record struct Level(string Name, int Rank)
{
    /// <summary>其他级：未受保护的普通业务代码（内置，秩 0）。</summary>
    public static readonly Level Other = new("other", 0);

    /// <summary>半核心级：受保护但允许被其他级依赖/调用（内置，秩 1）。</summary>
    public static readonly Level SemiCore = new("semi-core", 1);

    /// <summary>核心级：最高保护，只允许同级调用；不得反向依赖低级别（内置，秩 2）。</summary>
    public static readonly Level Core = new("core", 2);

    /// <summary>是否为 <c>default(Level)</c>（未赋值；声明面不产出此值）。</summary>
    public bool IsDefault => Name is null;
}

/// <summary>
/// 级别名 → 秩的唯一解析表（**多层的载体**）。
/// <para>未声明 <c>levels</c> ⇒ <see cref="BuiltIn"/>（core=2 / semi-core=1 / other=0）。</para>
/// <para>失败姿态：空表、空名、重名 ⇒ 抛（声明面不做兜底）。</para>
/// </summary>
public sealed class LevelTable
{
    private readonly Dictionary<string, Level> _byName;
    private readonly Level[] _all;

    /// <summary>内置三级表（缺省口径）。</summary>
    public static LevelTable BuiltIn { get; } = new(new[] { Level.Core, Level.SemiCore, Level.Other });

    /// <summary>由声明面给出的级别集合建表（顺序无关；按秩降序暴露）。</summary>
    public LevelTable(IEnumerable<Level> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);

        var list = levels.ToArray();
        if (list.Length == 0)
        {
            throw new ArgumentException("级别表不能为空（至少一层）", nameof(levels));
        }

        _byName = new Dictionary<string, Level>(StringComparer.OrdinalIgnoreCase);
        foreach (var level in list)
        {
            if (level.IsDefault || string.IsNullOrWhiteSpace(level.Name))
            {
                throw new ArgumentException("级别缺少名称", nameof(levels));
            }

            if (_byName.ContainsKey(level.Name))
            {
                throw new ArgumentException($"级别名重复：{level.Name}", nameof(levels));
            }

            _byName[level.Name.Trim()] = level;
        }

        _all = list.OrderByDescending(static l => l.Rank).ToArray();
    }

    /// <summary>全部级别（按秩降序）。</summary>
    public IReadOnlyList<Level> All => _all;

    /// <summary>解析级别名（大小写不敏感）。</summary>
    public bool TryGet(string? name, out Level level)
    {
        if (!string.IsNullOrWhiteSpace(name) && _byName.TryGetValue(name.Trim(), out level))
        {
            return true;
        }

        level = default;
        return false;
    }

    /// <summary>该级别是否属于本表（名与秩同时匹配）。</summary>
    public bool Contains(Level level) => TryGet(level.Name, out var found) && found.Rank == level.Rank;
}

/// <summary>级别与文本的**唯一**互转（声明解析、诊断文案、门禁参数共用此口径）。</summary>
public static class LevelFacts
{
    /// <summary>内置级别（按秩从高到低）；多层声明请用 <see cref="LevelTable"/>。</summary>
    public static IReadOnlyList<Level> All => LevelTable.BuiltIn.All;

    /// <summary>规范名（声明面唯一写法）。</summary>
    public static string Name(Level level) => level.Name ?? "(unassigned)";

    /// <summary>秩（比较用；不对外承诺具体数字）。</summary>
    public static int Rank(Level level) => level.Rank;

    /// <summary>按内置三级解析级别名（向后兼容入口）。</summary>
    public static bool TryParse(string? text, out Level level)
        => LevelTable.BuiltIn.TryGet(text, out level);

    /// <summary>按给定级别表解析（**多层声明的唯一入口**）。</summary>
    public static bool TryParse(string? text, LevelTable table, out Level level)
        => (table ?? throw new ArgumentNullException(nameof(table))).TryGet(text, out level);

    /// <summary>按内置三级解析；非法 ⇒ 抛（声明面不做兜底）。</summary>
    public static Level Parse(string? text)
        => TryParse(text, out var level)
            ? level
            : throw new ArgumentException(
                $"非法级别名 '{text}'（允许：{string.Join(" / ", All.Select(static l => l.Name))}）",
                nameof(text));
}
