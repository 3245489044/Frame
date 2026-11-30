#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Composition.PortAssembly;

/// <summary>
/// 装配事实构建器（唯一汇总点）：期望集 × 装配报告 × 外部缺口 ⇒ 一条 <see cref="AssemblyFact"/>。
/// <para>三类缺口在此统一：<see cref="AssemblyGapKind.Missing"/> 由「期望 − 已绑定」与「需求无提供方」推导；
/// <see cref="AssemblyGapKind.Degraded"/> 由逐端口降级结果推导；<see cref="AssemblyGapKind.Unroutable"/>
/// 由「绑定未声明端口」与外部路由探针（IEF）显式追加。</para>
/// <para>外部来源（intent 探针、运行身份）只经 <see cref="AddGap"/> 追加条目，不改本类的推导规则。</para>
/// </summary>
public sealed class AssemblyFactBuilder
{
    private readonly PortExpectation _expectation;
    private readonly PortRegistrationReport _report;
    private readonly List<AssemblyGap> _externalGaps = new();

    /// <summary>按期望集与装配报告构建。</summary>
    /// <param name="expectation">端口期望集（来自载体声明）。</param>
    /// <param name="report">逐端口装配报告（未装配则为空报告）。</param>
    public AssemblyFactBuilder(PortExpectation expectation, PortRegistrationReport? report = null)
    {
        _expectation = expectation ?? throw new ArgumentNullException(nameof(expectation));
        _report = report ?? PortRegistrationReport.Empty;
    }

    /// <summary>追加一条外部缺口（来源词表由调用方给出，如 intent / identity）。</summary>
    /// <param name="gap">缺口。</param>
    public AssemblyFactBuilder AddGap(AssemblyGap gap)
    {
        _externalGaps.Add(gap ?? throw new ArgumentNullException(nameof(gap)));
        return this;
    }

    /// <summary>追加一组外部缺口（供多个来源各自收集后一次合并）。</summary>
    /// <param name="gaps">缺口集。</param>
    public AssemblyFactBuilder AddGaps(IEnumerable<AssemblyGap> gaps)
    {
        ArgumentNullException.ThrowIfNull(gaps);
        foreach (var gap in gaps) AddGap(gap);
        return this;
    }

    /// <summary>追加一条降级缺口（等价 <see cref="AddGap"/> + <see cref="AssemblyGap.Degraded"/>）。</summary>
    /// <param name="source">来源。</param>
    /// <param name="subject">主体。</param>
    /// <param name="reasonCode">原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public AssemblyFactBuilder AddDegraded(string source, string subject, string reasonCode, string? detail = null)
        => AddGap(AssemblyGap.Degraded(source, subject, reasonCode, detail));

    /// <summary>追加一条不可路由缺口。</summary>
    /// <param name="source">来源。</param>
    /// <param name="subject">主体。</param>
    /// <param name="reasonCode">原因码。</param>
    /// <param name="detail">细节（可空）。</param>
    public AssemblyFactBuilder AddUnroutable(string source, string subject, string reasonCode, string? detail = null)
        => AddGap(AssemblyGap.Unroutable(source, subject, reasonCode, detail));

    /// <summary>构建指定作用域的装配事实（端口缺口由期望集与报告推导，重复缺口去重）。</summary>
    /// <param name="scope">作用域（一次运行/一次装配的唯一身份）。</param>
    public AssemblyFact Build(string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        var outcomes = _report.Outcomes.ToDictionary(
            static outcome => outcome.Port,
            static outcome => outcome,
            StringComparer.Ordinal);
        var expected = new HashSet<string>(_expectation.Expected, StringComparer.Ordinal);

        var gaps = new List<AssemblyGap>();
        var bound = 0;

        foreach (var port in _expectation.Expected)
        {
            if (!outcomes.TryGetValue(port, out var outcome) || outcome.State == PortBindState.Unbound)
            {
                gaps.Add(AssemblyGap.Missing(
                    "port",
                    port,
                    outcome?.ReasonCode ?? "port-unbound",
                    outcome?.Detail));
                continue;
            }

            bound++;
            if (outcome.State == PortBindState.Degraded)
            {
                gaps.Add(AssemblyGap.Degraded(
                    "port",
                    port,
                    outcome.ReasonCode ?? "port-degraded",
                    outcome.Detail));
            }
        }

        // 需求端口无任何载体声明提供：声明期即缺件，不等到运行期才发现不可路由。
        foreach (var port in _expectation.Unprovided)
        {
            gaps.Add(AssemblyGap.Missing(
                "port",
                port,
                "requirement-unprovided",
                "该端口被声明为需求，但无任何载体声明提供"));
        }

        // 绑定了声明之外的端口：运行期不得路由未声明能力（08 载体能力声明纪律）。
        foreach (var outcome in _report.Outcomes)
        {
            if (!expected.Contains(outcome.Port))
            {
                gaps.Add(AssemblyGap.Unroutable(
                    "port",
                    outcome.Port,
                    "undeclared-binding",
                    "该端口已绑定，但不在任何载体的能力声明中"));
            }
        }

        gaps.AddRange(_externalGaps);

        return new AssemblyFact(scope, _expectation.Expected.Count, bound, gaps, _expectation.Carriers);
    }
}
