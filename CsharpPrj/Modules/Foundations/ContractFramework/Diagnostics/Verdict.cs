#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace ContractFramework.Diagnostics;

/// <summary>裁决结论值域（唯一形态）。序数即严重度，聚合时取最大者。</summary>
public enum VerdictOutcome
{
    /// <summary>通过（唯一可放行值）。</summary>
    Green = 0,

    /// <summary>显式不适用（必须携带声明原因，不计入通过）。</summary>
    NotApplicable = 1,

    /// <summary>降级可用（不阻断启动，但非全绿）。</summary>
    Degraded = 2,

    /// <summary>不可判定（判据载体缺失/不合格 ⇒ 不得当作通过）。</summary>
    Unknown = 3,

    /// <summary>红（阻断）。</summary>
    Red = 4,
}

/// <summary>决定项：把「结论不是绿」变成可执行线索。</summary>
public enum VerdictDecisive
{
    /// <summary>无（Green / NotApplicable）。</summary>
    None = 0,

    /// <summary>真错误或真失败单元。</summary>
    Errors = 1,

    /// <summary>仅告警阻断策略触发。</summary>
    Warnings = 2,

    /// <summary>缺件（部署清单 / 资产 / 依赖）。</summary>
    Missing = 3,

    /// <summary>产物陈旧（生效面 ≠ 构建产物）。</summary>
    Stale = 4,

    /// <summary>不可判定（无载体 / 载体不合格）。</summary>
    Unverifiable = 5,
}

/// <summary>
/// 一次裁决的**唯一形态**：{结论, 计数, 决定项, 原因集, 生效策略, 来源}。
/// <para>为什么要它：裁决在返回路径上被压成 <c>bool</c> 或重新拼成 <c>string</c> 时，原因集随之丢失
/// （典型症状：<c>attached=12/12</c> 却报「未全部装配；失败明细：(none)」）。本类型把
/// 「非绿必须带原因」变成**构造期不变量**，使该形态在源码层写不出来。</para>
/// <para>纪律：① 跨层只传 <see cref="Verdict"/>（禁 bool/string 作裁决出口）；② 文本化只经
/// <see cref="Describe"/>；③ 父级只经 <see cref="Aggregate"/> 上卷（禁各宿主自算 hasError）；
/// ④ 判据仍归各域（本类型只定形态，不定词表 —— 对齐 J3：基座不含域词）。</para>
/// <para>crit:micro —— 只统一裁决形态，不改变任何判定。</para>
/// </summary>
public sealed class Verdict
{
    private static readonly IReadOnlyDictionary<string, int> EmptyCounters
        = new Dictionary<string, int>(StringComparer.Ordinal);

    private Verdict(
        string domain,
        VerdictOutcome outcome,
        IReadOnlyDictionary<string, int> counters,
        VerdictDecisive decisive,
        IReadOnlyList<OutletRecord> reasons,
        IReadOnlyList<string> policies,
        string sourceId,
        string sourceFingerprint)
    {
        Domain = domain;
        Outcome = outcome;
        Counters = counters;
        Decisive = decisive;
        Reasons = reasons;
        Policies = policies;
        SourceId = sourceId;
        SourceFingerprint = sourceFingerprint;
    }

    /// <summary>裁决域（域词由调用方注入；本类型不内置任何域词）。</summary>
    public string Domain { get; }

    /// <summary>结论。</summary>
    public VerdictOutcome Outcome { get; }

    /// <summary>计数快照（结构事实；与结论同源）。</summary>
    public IReadOnlyDictionary<string, int> Counters { get; }

    /// <summary>决定项。</summary>
    public VerdictDecisive Decisive { get; }

    /// <summary>原因集（非绿必非空；每条都是可复算的结构事实）。</summary>
    public IReadOnlyList<OutletRecord> Reasons { get; }

    /// <summary>生效策略原文（如 <c>warnings-block</c>），让「为什么红」可追。</summary>
    public IReadOnlyList<string> Policies { get; }

    /// <summary>产出者标识（归因用）。</summary>
    public string SourceId { get; }

    /// <summary>产出者内容指纹（可选；源不一致即判据不可判定）。</summary>
    public string SourceFingerprint { get; }

    /// <summary>是否全绿（验收口径：全绿才可宣称「无告警通过」）。</summary>
    public bool IsOk => Outcome == VerdictOutcome.Green;

    /// <summary>
    /// 是否可进入启动/发布相位（**启动门唯一判据**）：<see cref="VerdictOutcome.Green"/> 或
    /// <see cref="VerdictOutcome.Degraded"/>。
    /// <para>
    /// 与 <see cref="IsOk"/> 的分工：Degraded = 装配可达但存在已分类的 advisory，属「可用但不全绿」；
    /// 把 <see cref="IsOk"/> 当启动门会把 advisory 升级为启动失败（历史缺陷）。Unknown/NotApplicable/Red 不放行。
    /// </para>
    /// </summary>
    public bool IsAdmissibleToStart => Outcome is VerdictOutcome.Green or VerdictOutcome.Degraded;

    /// <summary>是否需要处置（非绿）。</summary>
    public bool RequiresAttention => !IsOk;

    /// <summary>造一条通过裁决。</summary>
    /// <param name="domain">裁决域。</param>
    /// <param name="counters">计数快照。</param>
    /// <param name="policies">生效策略。</param>
    /// <param name="sourceId">产出者标识。</param>
    /// <param name="sourceFingerprint">产出者内容指纹。</param>
    public static Verdict Green(
        string domain,
        IReadOnlyDictionary<string, int>? counters = null,
        IEnumerable<string>? policies = null,
        string sourceId = "",
        string sourceFingerprint = "")
        => new(
            domain,
            VerdictOutcome.Green,
            counters ?? EmptyCounters,
            VerdictDecisive.None,
            Array.Empty<OutletRecord>(),
            policies?.ToArray() ?? Array.Empty<string>(),
            sourceId,
            sourceFingerprint);

    /// <summary>
    /// 造一条裁决。**非绿必须带原因**（缺失即抛 <c>verdict.reason-missing</c>），
    /// 这是把「失败无原因」挡在构造期的唯一闸。
    /// </summary>
    /// <param name="domain">裁决域。</param>
    /// <param name="outcome">结论。</param>
    /// <param name="decisive">决定项。</param>
    /// <param name="counters">计数快照。</param>
    /// <param name="reasons">原因集。</param>
    /// <param name="policies">生效策略。</param>
    /// <param name="sourceId">产出者标识。</param>
    /// <param name="sourceFingerprint">产出者内容指纹。</param>
    /// <exception cref="ArgumentException">非绿且原因集为空。</exception>
    public static Verdict Create(
        string domain,
        VerdictOutcome outcome,
        VerdictDecisive decisive,
        IReadOnlyDictionary<string, int>? counters = null,
        IEnumerable<OutletRecord>? reasons = null,
        IEnumerable<string>? policies = null,
        string sourceId = "",
        string sourceFingerprint = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);

        var reasonList = reasons?.Where(r => !r.IsNone).ToArray() ?? Array.Empty<OutletRecord>();
        if (outcome != VerdictOutcome.Green && reasonList.Length == 0)
        {
            throw new ArgumentException(
                $"verdict.reason-missing: domain={domain}, outcome={outcome}（非绿裁决必须携带原因集）",
                nameof(reasons));
        }

        return new Verdict(
            domain,
            outcome,
            counters ?? EmptyCounters,
            outcome == VerdictOutcome.Green ? VerdictDecisive.None : decisive,
            reasonList,
            policies?.ToArray() ?? Array.Empty<string>(),
            sourceId,
            sourceFingerprint);
    }

    /// <summary>造一条「不可判定」裁决（载体缺失/不合格的唯一出口，禁降级成通过）。</summary>
    /// <param name="domain">裁决域。</param>
    /// <param name="code">受控码。</param>
    /// <param name="subject">主体（可空）。</param>
    /// <param name="detail">细节（可空）。</param>
    /// <param name="sourceId">产出者标识。</param>
    public static Verdict Unknown(
        string domain, string code, string? subject = null, string? detail = null, string sourceId = "")
        => Create(
            domain,
            VerdictOutcome.Unknown,
            VerdictDecisive.Unverifiable,
            reasons: new[] { new OutletRecord(code, scope: domain, subject: subject, detail: detail) },
            sourceId: sourceId);

    /// <summary>造一条「缺件」裁决。</summary>
    /// <param name="domain">裁决域。</param>
    /// <param name="code">受控码。</param>
    /// <param name="subject">主体（可空）。</param>
    /// <param name="detail">细节（可空）。</param>
    /// <param name="counters">计数快照。</param>
    /// <param name="sourceId">产出者标识。</param>
    public static Verdict Missing(
        string domain, string code, string? subject = null, string? detail = null,
        IReadOnlyDictionary<string, int>? counters = null, string sourceId = "")
        => Create(
            domain,
            VerdictOutcome.Degraded,
            VerdictDecisive.Missing,
            counters,
            new[] { new OutletRecord(code, scope: domain, subject: subject, detail: detail) },
            sourceId: sourceId);

    /// <summary>
    /// 父级上卷：结论取最严、原因并集、计数合并（同名相加）、策略去重。
    /// <para>禁各宿主自算 <c>hasError</c> —— 所有汇总点只调本方法。</para>
    /// </summary>
    /// <param name="domain">父级裁决域。</param>
    /// <param name="parts">子裁决集合。</param>
    /// <param name="sourceId">产出者标识。</param>
    public static Verdict Aggregate(string domain, IEnumerable<Verdict> parts, string sourceId = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ArgumentNullException.ThrowIfNull(parts);

        var list = parts.Where(p => p is not null).ToArray();
        if (list.Length == 0)
        {
            return Create(
                domain,
                VerdictOutcome.Unknown,
                VerdictDecisive.Unverifiable,
                reasons: new[] { new OutletRecord("verdict.aggregate-empty", scope: domain, detail: "无子裁决（不可判定）") },
                sourceId: sourceId);
        }

        var outcome = list.Select(p => p.Outcome).Max();
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var part in list)
        {
            foreach (var pair in part.Counters)
            {
                counters[pair.Key] = counters.TryGetValue(pair.Key, out var existing)
                    ? existing + pair.Value
                    : pair.Value;
            }
        }

        var reasons = list.SelectMany(p => p.Reasons).ToArray();
        var policies = list.SelectMany(p => p.Policies).Distinct(StringComparer.Ordinal).ToArray();
        var decisive = list
            .Where(p => p.Decisive != VerdictDecisive.None)
            .OrderByDescending(p => p.Outcome)
            .Select(p => p.Decisive)
            .FirstOrDefault();

        return new Verdict(domain, outcome, counters, decisive, reasons, policies, sourceId, string.Empty);
    }

    /// <summary>
    /// 唯一文本化点：<c>domain=…, outcome=…, decisive=…, counters={…}, policies=…, reasons=…</c>。
    /// <para>调用点禁再手拼「前缀 + 计数 + 原因」，否则同一失败出现多种写法。</para>
    /// </summary>
    public string Describe()
    {
        var counters = Counters.Count == 0
            ? "-"
            : string.Join(",", Counters.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
        var reasons = Reasons.Count == 0
            ? "(none)"
            : string.Join(" | ", Reasons.Select(r => r.Render()));
        var policies = Policies.Count == 0 ? "-" : string.Join(",", Policies);

        return $"domain={Domain}, outcome={Outcome}, decisive={Decisive}, counters={{{counters}}}, policies={policies}, reasons={reasons}";
    }

    /// <inheritdoc />
    public override string ToString() => Describe();
}

/// <summary>
/// 非绿裁决的异常载体：**只搬运** <see cref="Verdict"/>，不重新拼装原因。
/// <para>继承 <see cref="InvalidOperationException"/>，使既有 <c>catch (InvalidOperationException)</c> 行为不变。</para>
/// </summary>
public class VerdictException : InvalidOperationException
{
    /// <summary>用「作用域 + 裁决」构造异常；消息由 <see cref="Verdict.Describe"/> 单源产出。</summary>
    /// <param name="scope">失败作用域（人的可读前缀，不含判定信息）。</param>
    /// <param name="verdict">裁决。</param>
    public VerdictException(string scope, Verdict verdict)
        : base(BuildMessage(scope, verdict))
    {
        Verdict = verdict;
    }

    /// <summary>被搬运的裁决（消费方读取原因集，不解析消息文本）。</summary>
    public Verdict Verdict { get; }

    private static string BuildMessage(string scope, Verdict verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return $"{scope}（fail-closed）：{verdict.Describe()}";
    }
}
