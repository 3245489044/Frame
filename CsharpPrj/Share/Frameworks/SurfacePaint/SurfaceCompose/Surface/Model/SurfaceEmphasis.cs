#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 强调规则（声明面 <c>ui/presentation.regions.json:emphasis</c> 的机制投影）。
/// <para>顺序即语义：先按 <see cref="LevelRank"/> 降序，再按声明序；首个命中即返回。禁在载体侧二次判定。</para>
/// </summary>
/// <param name="Rule">规则标识（声明词；仅用于诊断与门禁定位）。</param>
/// <param name="State">命中的结构事实词集合（terminal / error / unknown / running / selected …）。只允许结构事实词。</param>
/// <param name="Level">强调级别（L1/L2；L2 优先）。</param>
/// <param name="Style">视觉 token（载体只透传，不解释）。</param>
/// <param name="DefaultOpen">默认展开（折叠初态）。</param>
public sealed record EmphasisRule(
    string Rule,
    IReadOnlyList<string> State,
    string Level,
    string Style,
    bool DefaultOpen = true)
{
    /// <summary>级别排序值（L2 &gt; L1；未声明按 L1）。</summary>
    public int LevelRank => string.Equals(Level, "L2", StringComparison.OrdinalIgnoreCase) ? 2 : 1;

    /// <summary>结构事实词是否命中。</summary>
    /// <param name="facts">结构事实词集合（调用方用场景事实构造）。</param>
    public bool Matches(IReadOnlyCollection<string> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        foreach (var word in State)
        {
            if (word.Length == 0) continue;
            foreach (var fact in facts)
            {
                if (string.Equals(word, fact, StringComparison.Ordinal)) return true;
            }
        }

        return false;
    }
}

/// <summary>
/// 聚类规则（声明面 <c>ui/presentation.regions.json:clusters</c> 的机制投影）。
/// <para>只承载阈值与轴词；分组实现仍在唯一合成入口，禁在载体侧重排。</para>
/// </summary>
/// <param name="Id">聚类标识（视角 <c>cluster</c> 列引用它）。</param>
/// <param name="Primary">主分组轴（登记词）。</param>
/// <param name="ThenBy">次分组轴（登记词，有序）。</param>
/// <param name="Merge">合并词（登记词；call-result 等）。</param>
/// <param name="CollapseAt">子项数阈值（0 = 不按数量折叠）。</param>
/// <param name="BytesAt">字节阈值（0 = 不按体积折叠）。</param>
/// <param name="Summary">摘要分量（登记词，逗号分隔）。</param>
/// <param name="DefaultOpen">默认展开（阈值未触发时的初态）。</param>
public sealed record ClusterSpec(
    string Id,
    string Primary,
    IReadOnlyList<string> ThenBy,
    IReadOnlyList<string> Merge,
    int CollapseAt,
    int BytesAt,
    string Summary,
    bool DefaultOpen = true)
{
    /// <summary>空聚类（未声明 ⇒ 阈值不生效，行为退回分类折叠）。</summary>
    public static readonly ClusterSpec Empty = new(
        string.Empty,
        string.Empty,
        Array.Empty<string>(),
        Array.Empty<string>(),
        0,
        0,
        string.Empty,
        true);

    /// <summary>是否声明可用（有标识）。</summary>
    public bool IsDeclared => Id.Length > 0;
}

/// <summary>
/// 强调求值器（**唯一实现**）：结构事实 ∪ 声明规则 → 强调 token。
/// <para>2D 节点与 3D 场景必须共用本求值器（禁各写一套映射）。</para>
/// </summary>
public static class SurfaceEmphasis
{
    /// <summary>未匹配任何规则时的兜底（类静态声明；null = 不强调）。</summary>
    /// <param name="classId">呈现类。</param>
    /// <param name="surfaceWord">结构面词。</param>
    /// <param name="terminal">终答事实（true/false；null = 未知，不产生 terminal 事实）。</param>
    /// <param name="rules">声明规则（空 ⇒ 只用类静态兜底）。</param>
    /// <param name="classFallback">类静态强调 token（声明面 classes.*.emphasis）。</param>
    public static string? Evaluate(
        string? classId,
        string surfaceWord,
        bool? terminal,
        IReadOnlyList<EmphasisRule> rules,
        string? classFallback)
    {
        var facts = FactsOf(classId, surfaceWord, terminal);
        EmphasisRule? best = null;
        foreach (var rule in rules)
        {
            if (!rule.Matches(facts)) continue;
            if (best is null || rule.LevelRank > best.LevelRank) best = rule;
        }

        if (best is not null) return best.Style;
        return string.IsNullOrWhiteSpace(classFallback) ? null : classFallback;
    }

    /// <summary>命中规则的默认展开态（未命中 ⇒ null：沿用载体/声明兜底）。</summary>
    public static bool? DefaultOpenOf(
        string? classId, string surfaceWord, bool? terminal, IReadOnlyList<EmphasisRule> rules)
    {
        var facts = FactsOf(classId, surfaceWord, terminal);
        EmphasisRule? best = null;
        foreach (var rule in rules)
        {
            if (!rule.Matches(facts)) continue;
            if (best is null || rule.LevelRank > best.LevelRank) best = rule;
        }

        return best?.DefaultOpen;
    }

    /// <summary>结构事实词（只由结构事实构造：类标识 / 结构面 / 终答位）。</summary>
    private static IReadOnlyCollection<string> FactsOf(string? classId, string surfaceWord, bool? terminal)
    {
        var facts = new List<string>(4);
        if (terminal == true) facts.Add("terminal");
        if (!string.IsNullOrWhiteSpace(classId)) facts.Add(classId!);
        if (!string.IsNullOrWhiteSpace(surfaceWord)) facts.Add(surfaceWord);
        return facts;
    }
}
