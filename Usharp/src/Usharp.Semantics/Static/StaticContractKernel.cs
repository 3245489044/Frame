using System;
using System.Collections.Generic;
using System.Linq;

namespace Usharp.Semantics;

/// <summary>
/// 一条静态契约规则：<c>规则 id + 诊断码 + 作用事实种类 + 谓词名 + 谓词参数</c>。
/// <para>
/// 规则的**全部**语义由谓词与参数表达 —— 本层不写「一条规则一段 C# 分支」，
/// 新增判据只加一条规则条目（数据），不加代码；这是静态框架能否通用的分水岭。
/// </para>
/// </summary>
/// <param name="RuleId">规则标识（稳定、可引用；用于豁免与报告）。</param>
/// <param name="Code">诊断码（须在 <see cref="UsharpDiagnosticCatalog"/> 登记）。</param>
/// <param name="Scope">作用事实种类（谓词只遍历该种类）。</param>
/// <param name="Predicate">谓词名（须在 <see cref="StaticContractKernel"/> 注册）。</param>
/// <param name="Args">谓词参数（字段名/目标种类/豁免前缀等）。</param>
public sealed record StaticRuleSpec(
    string RuleId,
    string Code,
    StaticFactKind Scope,
    string Predicate,
    IReadOnlyDictionary<string, string> Args)
{
    /// <summary>取参数（未提供 ⇒ 空串；空串与「未提供」在谓词层等价）。</summary>
    public string Arg(string name) => Args.TryGetValue(name, out var value) ? value : string.Empty;

    /// <summary>构造规则（参数用元组书写，避免规则目录被字典样板淹没）。</summary>
    public static StaticRuleSpec Of(
        string ruleId, string code, StaticFactKind scope, string predicate,
        params (string Key, string Value)[] args)
    {
        var bag = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in args) bag[key] = value;
        return new StaticRuleSpec(ruleId, code, scope, predicate, bag);
    }
}

/// <summary>一条静态违规：规则的结论 + 归因位置 + expected/actual（禁自由文本当判据）。</summary>
public sealed record StaticViolation(
    string RuleId,
    string Code,
    StaticFactKind FactKind,
    string FactId,
    string File,
    int Line,
    string Detail,
    string Expected,
    string Actual);

/// <summary>谓词签名：读事实集 + 规则参数，产出违规（纯函数，无副作用）。</summary>
public delegate IEnumerable<StaticViolation> StaticPredicate(StaticFactSet facts, StaticRuleSpec rule);

/// <summary>
/// 静态内核：谓词注册表 + 规则执行器。
/// <para>
/// 两条硬约束：① 规则引用未注册谓词 ⇒ **抛**（禁静默放行，否则规则存在但不生效＝假绿）；
/// ② 违规按 <c>码|位置|事实|细节</c> 去重（同一缺陷被多条规则命中只报一次，避免噪音掩盖真因）。
/// </para>
/// </summary>
public sealed class StaticContractKernel
{
    private readonly Dictionary<string, StaticPredicate> _predicates = new(StringComparer.Ordinal);

    /// <summary>注册谓词（同名覆盖 ⇒ 违反「单一实现」，仅在装配期重建内核时发生）。</summary>
    public StaticContractKernel Register(string name, StaticPredicate predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(predicate);
        _predicates[name] = predicate;
        return this;
    }

    /// <summary>已注册谓词名集（供元规则/自检核对，不用于执行）。</summary>
    public IReadOnlySet<string> Registered => _predicates.Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>执行规则集（顺序 = 规则序；违规按声明序与去重键稳定）。</summary>
    public IReadOnlyList<StaticViolation> Run(StaticFactSet facts, IEnumerable<StaticRuleSpec> rules)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(rules);

        var violations = new List<StaticViolation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rule in rules)
        {
            if (!_predicates.TryGetValue(rule.Predicate, out var predicate))
                throw new InvalidOperationException(
                    $"静态契约规则 '{rule.RuleId}' 引用了未注册谓词 '{rule.Predicate}'（禁静默放行）");

            foreach (var violation in predicate(facts, rule))
            {
                var key = $"{violation.Code}|{violation.File}|{violation.Line}|{violation.FactId}|{violation.Detail}";
                if (seen.Add(key)) violations.Add(violation);
            }
        }

        return violations;
    }
}
