using System;
using System.Collections.Generic;

namespace Feature;

/// <summary>
/// 功能声明：一个顶层使用功能 = 一条 <see cref="FeatureSpec"/>（可含多个 facet，顺序 = 声明序）。
/// <para>字段名沿用 <c>BlockId</c>/<c>Facets</c>：消费者只换类型与命名空间，不产生第二套字段口径。</para>
/// </summary>
/// <param name="BlockId">稳定 id（禁行号/下标）。</param>
/// <param name="Kind">功能类（受控词由调用方声明；内核只作不透明标签）。</param>
/// <param name="Label">功能头元信息（只读；用户改头 ⇒ 解析拒绝）。</param>
/// <param name="Subject">实体引用（可空）。</param>
/// <param name="Facets">facet 集（声明序）。</param>
/// <param name="Order">稳定排序主键。</param>
/// <param name="ParentBlockId">归属功能（视图分组用；根为 null）。</param>
/// <param name="IsCellRoot">是否视图格根。</param>
/// <param name="Status">状态词（仅根用；可空）。</param>
/// <param name="Verdict">判定词（仅根用；可空）。</param>
public sealed record FeatureSpec(
    string BlockId,
    string Kind,
    string Label,
    FeatureSubject? Subject,
    IReadOnlyList<FeatureFacet> Facets,
    int Order = 0,
    string? ParentBlockId = null,
    bool IsCellRoot = false,
    string? Status = null,
    string? Verdict = null);

/// <summary>实体引用（不透明）：内核不解释 <c>Kind</c> 语义（节点/轮次等只在事实源）。</summary>
public sealed record FeatureSubject(string Kind, string Identity);

/// <summary>
/// 唯一写目标（不透明）：<c>Domain</c> + <c>Key</c>（+ 可选 <c>Field</c>）。
/// <para>内核只搬运，不解释域语义（域分派在 handler/provider）。</para>
/// </summary>
public sealed record FeatureTarget(string Domain, string Key, string? Field = null)
{
    /// <summary>规范形态：<c>domain:key</c> 或 <c>domain:key#field</c>。</summary>
    public override string ToString()
        => string.IsNullOrWhiteSpace(Field) ? Domain + ":" + Key : Domain + ":" + Key + "#" + Field;

    /// <summary>解析规范形态；空/非法 ⇒ null（调用方决定 fault，禁静默造目标）。</summary>
    public static FeatureTarget? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var text = value!.Trim();
        var hash = text.IndexOf('#');
        var field = hash >= 0 ? text[(hash + 1)..] : null;
        var head = hash >= 0 ? text[..hash] : text;

        var colon = head.IndexOf(':');
        if (colon <= 0 || colon == head.Length - 1) return null;

        var domain = head[..colon];
        var key = head[(colon + 1)..];
        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(key)) return null;

        return new FeatureTarget(domain, key, string.IsNullOrWhiteSpace(field) ? null : field);
    }
}
