#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Plate.JsonMethod.Utilities;

namespace Share.Conversation.Rendering.Surface;

/// <summary>棘轮判定结果：只降不升（新增 = 红；减少 = 允许，需同批下调基线）。</summary>
/// <param name="Passed">是否通过（无新增且当前条目数 ≤ 基线）。</param>
/// <param name="Added">基线外新增的事实键（任一即红）。</param>
/// <param name="Removed">基线内已消失的事实键（允许；提示同批下调基线）。</param>
/// <param name="BaselineCount">基线条目数。</param>
/// <param name="CurrentCount">当前差异账条目数。</param>
public sealed record StyleFactRatchet(
    bool Passed, IReadOnlyList<string> Added, IReadOnlyList<string> Removed, int BaselineCount, int CurrentCount);

/// <summary>
/// 差异账基线（B0 棘轮）：只登记事实键，不存值；值由 <see cref="StyleFactView"/> 每次现读。
/// <para>解析失败 ⇒ <see cref="Empty"/>（空基线 ⇒ 任何差异都是新增，fail-closed）。</para>
/// </summary>
public sealed class StyleFactBaseline
{
    /// <summary>基线文件哨兵。</summary>
    public const string SchemaName = "style-fact-diff-baseline-v1";

    /// <summary>空基线（不可解析 / 哨兵不符）：任何差异都判新增。</summary>
    public static readonly StyleFactBaseline Empty = new(Array.Empty<string>(), "unavailable");

    private StyleFactBaseline(IReadOnlyList<string> facts, string schema)
    {
        Facts = facts;
        Schema = schema;
    }

    /// <summary>基线事实键（有序；条目数即棘轮上界）。</summary>
    public IReadOnlyList<string> Facts { get; }

    /// <summary>实际生效的哨兵（不可解析 ⇒ <c>unavailable</c>）。</summary>
    public string Schema { get; }

    /// <summary>解析基线文本（只读；非对象 / 哨兵不符 ⇒ <see cref="Empty"/>）。</summary>
    /// <param name="json">基线文件文本（可空）。</param>
    public static StyleFactBaseline Parse(string? json)
    {
        var root = JsonTolerantReader.TryRootOrNull(json);
        if (root is not { ValueKind: JsonValueKind.Object } element) return Empty;
        if (!string.Equals(JsonTolerantReader.Str(element, "schema"), SchemaName, StringComparison.Ordinal))
        {
            return Empty;
        }

        var facts = (JsonTolerantReader.StrList(element, "facts") ?? Array.Empty<string>())
            .Where(fact => fact.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(fact => fact, StringComparer.Ordinal)
            .ToArray();
        return new StyleFactBaseline(facts, SchemaName);
    }

    /// <summary>按当前差异账判定棘轮（新增 = 红；减少 = 通过但提示下调基线）。</summary>
    /// <param name="diffs">当前差异账。</param>
    public StyleFactRatchet Compare(IReadOnlyList<StyleFactDiff> diffs)
    {
        ArgumentNullException.ThrowIfNull(diffs);

        var current = diffs
            .Select(diff => diff.Fact)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(fact => fact, StringComparer.Ordinal)
            .ToArray();

        var added = current.Where(fact => !Facts.Contains(fact, StringComparer.Ordinal)).ToArray();
        var removed = Facts.Where(fact => !current.Contains(fact, StringComparer.Ordinal)).ToArray();
        var passed = added.Length == 0 && current.Length <= Facts.Count;
        return new StyleFactRatchet(passed, added, removed, Facts.Count, current.Length);
    }
}
