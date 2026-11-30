#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using ContractFramework.Diagnostics;

namespace Modules.Composition.PortAssembly;

/// <summary>装配缺口种类（闭集）：缺失 / 降级 / 不可路由。</summary>
public enum AssemblyGapKind
{
    /// <summary>应有未有：声明期望存在但未绑定，或声明需求但无提供方。</summary>
    Missing = 0,

    /// <summary>已装配但降级（回退实现/能力不全；原因必须可读）。</summary>
    Degraded = 1,

    /// <summary>不可路由：绑定/注册了声明之外的能力，或路由探针判定该能力不可达。</summary>
    Unroutable = 2,
}

/// <summary>
/// 一条装配缺口（唯一缺口形态）：种类 + 来源 + 主体 + 原因码 + 细节。
/// <para>三种来源载体（PostInit 裁决 / IEF 能力字符串 / RunIdentity 令牌）统一表达为同一形态，
/// 由 <see cref="AssemblyFact"/> 汇总成一条可回查事实。</para>
/// </summary>
public sealed record AssemblyGap
{
    /// <summary>造一条装配缺口。</summary>
    /// <param name="kind">缺口种类。</param>
    /// <param name="source">来源（如 port/intent/identity；词表属调用方）。</param>
    /// <param name="subject">主体（端口键 / 能力名 / 身份来源）。</param>
    /// <param name="reasonCode">受控原因码（可分类、可计数）。</param>
    /// <param name="detail">细节（可空）。</param>
    public AssemblyGap(
        AssemblyGapKind kind,
        string source,
        string subject,
        string reasonCode,
        string? detail = null)
    {
        Kind = kind;
        Source = Require(source, nameof(source));
        Subject = Require(subject, nameof(subject));
        ReasonCode = Require(reasonCode, nameof(reasonCode));
        Detail = detail;
    }

    /// <summary>缺口种类。</summary>
    public AssemblyGapKind Kind { get; }

    /// <summary>缺口来源（如 port/intent/identity；词表属调用方，内核不解释）。</summary>
    public string Source { get; }

    /// <summary>缺口主体（端口键 / 能力名 / 身份来源）。</summary>
    public string Subject { get; }

    /// <summary>受控原因码（可分类、可计数）。</summary>
    public string ReasonCode { get; }

    /// <summary>细节（可空）。</summary>
    public string? Detail { get; }

    /// <summary>造一条缺失缺口。</summary>
    /// <param name="source">来源。</param>
    /// <param name="subject">主体。</param>
    /// <param name="reasonCode">原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public static AssemblyGap Missing(string source, string subject, string reasonCode, string? detail = null)
        => new(AssemblyGapKind.Missing, source, subject, reasonCode, detail);

    /// <summary>造一条降级缺口。</summary>
    /// <param name="source">来源。</param>
    /// <param name="subject">主体。</param>
    /// <param name="reasonCode">原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public static AssemblyGap Degraded(string source, string subject, string reasonCode, string? detail = null)
        => new(AssemblyGapKind.Degraded, source, subject, reasonCode, detail);

    /// <summary>造一条不可路由缺口。</summary>
    /// <param name="source">来源。</param>
    /// <param name="subject">主体。</param>
    /// <param name="reasonCode">原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public static AssemblyGap Unroutable(string source, string subject, string reasonCode, string? detail = null)
        => new(AssemblyGapKind.Unroutable, source, subject, reasonCode, detail);

    private static string Require(string value, string parameterName)
        => string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("装配缺口的来源/主体/原因码均不得为空。", parameterName)
            : value.Trim();
}

/// <summary>
/// 装配完整度事实（唯一装配事实）：<c>factKey = assembly.completeness</c>。
/// <para>取代三份互不联通的载体：PostInit 的 <see cref="Verdict"/>、IEF 的一行能力字符串、RunIdentity 的一行令牌。
/// 三者都只是往 <see cref="Gaps"/> 追加条目，完整度与决定项由本事实统一给出。</para>
/// <para>不变量：① 决定项只能由缺口集与计数推导，不得在构造路径写死；② 无载体声明 ⇒ 不可判定（不是通过）；
/// ③ <see cref="VerdictRef"/> 可被 <see cref="AssemblyFactLedger"/> 反解回本事实。</para>
/// </summary>
public sealed class AssemblyFact
{
    /// <summary>事实键（唯一装配事实的命名空间坐标）。</summary>
    public const string Key = "assembly.completeness";

    /// <summary>判据文本（可机械复算）：缺失或不可路由为 0；降级允许存活但必须可查。</summary>
    public const string CriterionText = "missing==0 && unroutable==0";

    private const char RefSeparator = '@';

    /// <summary>造一条装配事实。</summary>
    /// <param name="scope">作用域（一次运行/一次装配的唯一身份）。</param>
    /// <param name="declared">声明期望端口数。</param>
    /// <param name="bound">已绑定端口数（含降级）。</param>
    /// <param name="gaps">装配缺口集（去重后按种类/来源/主体/原因码排序）。</param>
    /// <param name="carriers">参与声明的载体（Ordinal 升序）。</param>
    public AssemblyFact(
        string scope,
        int declared,
        int bound,
        IEnumerable<AssemblyGap>? gaps,
        IEnumerable<string>? carriers)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        if (declared < 0) throw new ArgumentOutOfRangeException(nameof(declared));
        if (bound < 0 || bound > declared)
            throw new ArgumentOutOfRangeException(nameof(bound), "已绑定端口数必须落在 [0, 声明数] 内。");

        Scope = scope;
        Declared = declared;
        Bound = bound;
        Gaps = NormalizeGaps(gaps);
        Carriers = (carriers ?? Array.Empty<string>())
            .Where(static carrier => !string.IsNullOrWhiteSpace(carrier))
            .Select(static carrier => carrier.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static carrier => carrier, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>事实键（恒为 <see cref="Key"/>）。</summary>
    public string FactKey => Key;

    /// <summary>作用域（一次运行/一次装配的唯一身份）。</summary>
    public string Scope { get; }

    /// <summary>声明期望端口数。</summary>
    public int Declared { get; }

    /// <summary>已绑定端口数（含降级）。</summary>
    public int Bound { get; }

    /// <summary>事实值（已装配/声明；无声明时写 <c>0/0</c>，不伪造分母）。</summary>
    public string Value => $"{Bound}/{Declared}";

    /// <summary>判据文本（值达到多少算坏的可复算表达式）。</summary>
    public string Criterion => CriterionText;

    /// <summary>装配缺口（去重、稳定序）。</summary>
    public IReadOnlyList<AssemblyGap> Gaps { get; }

    /// <summary>参与声明的载体（Ordinal 升序；空集 = 无载体）。</summary>
    public IReadOnlyList<string> Carriers { get; }

    /// <summary>无缺口。</summary>
    public bool IsComplete => Gaps.Count == 0;

    /// <summary>存在缺失缺口。</summary>
    public bool HasMissing => Gaps.Any(static gap => gap.Kind == AssemblyGapKind.Missing);

    /// <summary>存在降级缺口。</summary>
    public bool HasDegraded => Gaps.Any(static gap => gap.Kind == AssemblyGapKind.Degraded);

    /// <summary>存在不可路由缺口。</summary>
    public bool HasUnroutable => Gaps.Any(static gap => gap.Kind == AssemblyGapKind.Unroutable);

    /// <summary>
    /// 决定项（由事实推导，禁止写死）：缺失/不可路由 ⇒ <see cref="VerdictDecisive.Missing"/>；
    /// 仅降级 ⇒ <see cref="VerdictDecisive.Warnings"/>；无载体声明 ⇒ <see cref="VerdictDecisive.Unverifiable"/>。
    /// </summary>
    public VerdictDecisive Decisive
    {
        get
        {
            if (HasMissing || HasUnroutable) return VerdictDecisive.Missing;
            if (HasDegraded) return VerdictDecisive.Warnings;
            // 只读 Unverifiable 仅当确实无载体声明；有载体但声明集为空是「空装配成功」，不是不可判定。
            if (Carriers.Count == 0) return VerdictDecisive.Unverifiable;
            return VerdictDecisive.None;
        }
    }

    /// <summary>可回查引用（<c>assembly.completeness@scope</c>）；作为裁决的 <c>verdictRef</c> 落点。</summary>
    public string VerdictRef => Key + RefSeparator + Scope;

    /// <summary>本事实的计数快照（与结论同源，供裁决计数使用）。</summary>
    public IReadOnlyDictionary<string, int> Counters() => new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["assembly.declared"] = Declared,
        ["assembly.bound"] = Bound,
        ["assembly.gap.missing"] = Gaps.Count(static gap => gap.Kind == AssemblyGapKind.Missing),
        ["assembly.gap.degraded"] = Gaps.Count(static gap => gap.Kind == AssemblyGapKind.Degraded),
        ["assembly.gap.unroutable"] = Gaps.Count(static gap => gap.Kind == AssemblyGapKind.Unroutable),
    };

    /// <summary>
    /// 把事实投影为裁决（唯一投影点）：非绿原因集直接来自缺口，<c>sourceId</c> 即 <see cref="VerdictRef"/>。
    /// <para>PostInit 钩子不再自行写 <c>Partial</c> 的 <c>Unverifiable</c> 字面量，只调用本方法。</para>
    /// </summary>
    /// <param name="domain">裁决域（域词由调用方注入）。</param>
    public Verdict ToVerdict(string domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);

        var decisive = Decisive;
        if (decisive == VerdictDecisive.None)
            return Verdict.Green(domain, Counters(), sourceId: VerdictRef, sourceFingerprint: Value);

        var outcome = decisive == VerdictDecisive.Unverifiable ? VerdictOutcome.Unknown : VerdictOutcome.Degraded;
        var reasons = Gaps.Count == 0
            ? new[]
            {
                new OutletRecord(
                    "assembly.no-declaration",
                    scope: domain,
                    detail: "无载体声明（装配面不可判定）"),
            }
            : Gaps.Select(static gap => new OutletRecord(
                gap.ReasonCode,
                scope: gap.Source,
                subject: gap.Subject,
                detail: gap.Detail)).ToArray();

        return Verdict.Create(
            domain,
            outcome,
            decisive,
            Counters(),
            reasons,
            sourceId: VerdictRef,
            sourceFingerprint: Value);
    }

    private static IReadOnlyList<AssemblyGap> NormalizeGaps(IEnumerable<AssemblyGap>? gaps)
        => (gaps ?? Array.Empty<AssemblyGap>())
            .Where(static gap => gap is not null)
            .Distinct()
            .OrderBy(static gap => gap.Kind)
            .ThenBy(static gap => gap.Source, StringComparer.Ordinal)
            .ThenBy(static gap => gap.Subject, StringComparer.Ordinal)
            .ThenBy(static gap => gap.ReasonCode, StringComparer.Ordinal)
            .ToArray();
}
