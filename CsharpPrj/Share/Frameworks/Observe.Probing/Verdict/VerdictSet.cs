#nullable enable

using System;
using System.Collections.Generic;

namespace Share.Observe.Probing.Verdict;

/// <summary>裁决轴：能力 / 声明 / 兑现 / 运行期——同一条观察只能落在一条轴上。</summary>
public enum VerdictAxis
{
    Capability,
    Declaration,
    Realization,
    Runtime,
}

/// <summary>裁决严重度：Info = 事实、Degraded = 已降级、Fatal = 阻断。</summary>
public enum VerdictSeverity
{
    Info,
    Degraded,
    Fatal,
}

/// <summary>单条裁决事实（纯值对象，不含业务语义）。</summary>
/// <param name="Axis">所属裁决轴。</param>
/// <param name="Code">结构化的原因码（如 <c>unrealized-port</c>）。</param>
/// <param name="Detail">可选细节（同一 Axis+Code 下可区分不同实例）。</param>
/// <param name="Severity">该事实的严重度。</param>
public readonly record struct VerdictFact(VerdictAxis Axis, string Code, string? Detail, VerdictSeverity Severity);

/// <summary>
/// 裁决事实集合：只追加、按 <see cref="VerdictFact.Axis"/> + <see cref="VerdictFact.Code"/> + <see cref="VerdictFact.Detail"/>
/// 去重（同一事实重复登记不重复计数）。
/// <para>只读、无副作用：不引用任何业务命名空间，判定策略见 <see cref="VerdictPolicy"/>。</para>
/// </summary>
public sealed class VerdictSet
{
    private readonly List<VerdictFact> _facts = new();
    private readonly HashSet<(VerdictAxis Axis, string Code, string? Detail)> _seen = new();

    /// <summary>已登记事实（登记顺序）。</summary>
    public IReadOnlyList<VerdictFact> Facts => _facts;

    /// <summary>去重原因链（每条事实一个 <c>Axis:Code(Detail)</c> 文本，顺序 = 登记顺序）。</summary>
    public IReadOnlyList<string> ReasonChain
    {
        get
        {
            var chain = new List<string>(_facts.Count);
            foreach (var fact in _facts)
                chain.Add(Describe(fact));
            return chain;
        }
    }

    /// <summary>登记一条事实；同 Axis+Code+Detail 已存在时忽略。</summary>
    public void Add(VerdictFact fact)
    {
        if (_seen.Add((fact.Axis, fact.Code, fact.Detail)))
            _facts.Add(fact);
    }

    /// <summary>批量登记（逐条去重，语义同 <see cref="Add"/>）。</summary>
    public void AddRange(IEnumerable<VerdictFact> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        foreach (var fact in facts)
            Add(fact);
    }

    private static string Describe(VerdictFact fact)
    {
        var head = fact.Axis + ":" + fact.Code;
        return string.IsNullOrEmpty(fact.Detail) ? head : head + "(" + fact.Detail + ")";
    }
}

/// <summary>
/// 裁决策略：把 <see cref="VerdictSet"/> 归纳为唯一状态文本 + 原因列表。
/// <para>状态域封闭：<c>Ok</c> / <c>Degraded</c> / <c>Failed</c>，不产生第四种写法。</para>
/// <para>规则：Declaration+Fatal ⇒ Failed；Realization 且 Code 以 <c>not-delivered</c> / <c>unrealized</c> 结尾 ⇒ Degraded；其余 ⇒ Ok。</para>
/// </summary>
public sealed class VerdictPolicy
{
    private VerdictPolicy()
    {
    }

    /// <summary>归纳裁决：返回状态与**驱动该状态**的事实原因（Ok 时为空）。</summary>
    public static (string Status, string[] Reasons) Compose(VerdictSet set)
    {
        ArgumentNullException.ThrowIfNull(set);

        var failedReasons = new List<string>();
        var degradedReasons = new List<string>();

        foreach (var fact in set.Facts)
        {
            if (fact.Axis == VerdictAxis.Declaration && fact.Severity == VerdictSeverity.Fatal)
            {
                failedReasons.Add(Format(fact));
                continue;
            }

            if (fact.Axis == VerdictAxis.Realization && IsUnrealized(fact.Code))
                degradedReasons.Add(Format(fact));
        }

        if (failedReasons.Count > 0)
            return ("Failed", failedReasons.ToArray());

        if (degradedReasons.Count > 0)
            return ("Degraded", degradedReasons.ToArray());

        return ("Ok", Array.Empty<string>());
    }

    private static bool IsUnrealized(string? code)
        => code is not null
           && (code.EndsWith("not-delivered", StringComparison.Ordinal)
               || code.EndsWith("unrealized", StringComparison.Ordinal));

    private static string Format(VerdictFact fact)
        => string.IsNullOrEmpty(fact.Detail)
            ? fact.Axis + ":" + fact.Code
            : fact.Axis + ":" + fact.Code + "(" + fact.Detail + ")";
}
