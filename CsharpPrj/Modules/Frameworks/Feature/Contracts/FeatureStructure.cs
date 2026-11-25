using System.Collections.Generic;

namespace Feature;

/// <summary>
/// 结构编辑策略（由声明目录注入；内核只按接口问「能不能/路由到哪」）。
/// <para>纪律：接口不含任何领域词（块类型/状态词都由声明给出字符串），内核保持零域词。</para>
/// <para><c>null</c> 策略 = 现状 fail-closed（未知块/缺块/合并指令一律拒绝），保证零回归。</para>
/// </summary>
public interface IStructurePolicy
{
    /// <summary>该块类型是否允许某种结构操作（<c>add</c> / <c>remove</c> / <c>merge</c>）。</summary>
    bool Allows(string kind, string op);

    /// <summary>该块类型 + 操作的写路由（声明 <c>effect</c>；空串 = 未声明，调用方须拒绝）。</summary>
    string EffectOf(string kind, string op);

    /// <summary>该块类型的结构前提谓词（受控词；空串 = 无前提）。</summary>
    string StatusRuleOf(string kind);

    /// <summary>
    /// 该块类型 + 操作的结构前提谓词（受控词；空串 = 无前提）。
    /// <para>op 级声明优先，块级 <see cref="StatusRuleOf"/> 仅作兜底（禁同一前提两份声明各判各的）。</para>
    /// </summary>
    string WhenOf(string kind, string op);

    /// <summary>该块类型在新增块中允许出现的文本 facet id（声明序）。</summary>
    IReadOnlyList<string> FacetIdsOf(string kind);

    /// <summary>该块类型合并时可搬运的 facet id（空 = 全部可写文本 facet）。</summary>
    IReadOnlyList<string> MergeFacetsOf(string kind);

    /// <summary>该块类型合并时的正文分隔符（声明值）。</summary>
    string MergeSeparatorOf(string kind);
}

/// <summary>新增块中的一个文本 facet（正文原文）。</summary>
public sealed record FeatureAddFacet(string FacetId, string Text);

/// <summary>合并源块中的一个文本 facet（正文原文）。</summary>
public sealed record FeatureMergeFacet(string FacetId, string Text);
