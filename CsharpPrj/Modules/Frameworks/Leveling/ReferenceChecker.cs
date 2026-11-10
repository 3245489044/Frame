#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Leveling;

/// <summary>一条静态引用边（from → to）；<see cref="Line"/> 为引用发生行（0=未知）。</summary>
/// <param name="FromFile">引用方文件（绝对路径或仓库相对路径，均按声明 Root 口径给出）。</param>
/// <param name="ToFile">被引用文件。</param>
/// <param name="Line">引用所在行（1-based）。</param>
/// <param name="RuleId">外部工具给出的规则/依据（可选，仅透传）。</param>
public sealed record ReferenceEdge(
    string FromFile,
    string ToFile,
    int Line = 0,
    string? RuleId = null);

/// <summary>一次引用判决（纯值，不含违规对象）。</summary>
/// <param name="From">引用方级别。</param>
/// <param name="To">被引用方级别。</param>
/// <param name="IsAllowed">按 <see cref="LevelPolicy.IsReferenceAllowed"/> 是否放行。</param>
/// <param name="IsReverse">方向本身是否反向（from 秩 &gt; to 秩），与策略/豁免无关。</param>
/// <param name="IsIntermediateSkip">是否跳过中间级别。</param>
/// <param name="FromRuleId">引用方命中的级别规则 id。</param>
/// <param name="ToRuleId">被引用方命中的级别规则 id。</param>
public sealed record ReferenceCheck(
    Level From,
    Level To,
    bool IsAllowed,
    bool IsReverse,
    bool IsIntermediateSkip,
    string FromRuleId,
    string ToRuleId);

/// <summary>
/// 静态越级检测：对**已解析出的引用边**做级别判定（不执行代码、不解析语法）。
/// <para>边由调用方提供（Roslyn / 项目引用图 / 门禁扫描）；本类型只负责判据与定位。</para>
/// <para>判定优先级（反向依赖）：命中未用尽豁免 ⇒ <c>G-009</c> Warning 并计数；
/// 否则全局逃生阀开 ⇒ <c>G-010</c> Warning 并计数；否则 <c>G-003</c> Error。</para>
/// <para>方向合法但跳过中间级别 ⇒ <c>G-004</c> Warning；任一端未定级 ⇒ <c>G-001</c> Error。</para>
/// </summary>
public static class ReferenceChecker
{
    /// <summary>单边判定；任一端未定级 ⇒ 抛 <see cref="LevelingViolationException"/>。</summary>
    public static ReferenceCheck Check(LevelCatalog catalog, ReferenceEdge edge)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(edge);

        var fromResolution = catalog.Resolve(edge.FromFile);
        var toResolution = catalog.Resolve(edge.ToFile);
        if (fromResolution.Level is null || toResolution.Level is null)
        {
            var violations = new List<LevelingViolation>();
            if (fromResolution.Level is null)
            {
                violations.Add(catalog.CreateUnclassifiedViolation(fromResolution, edge.Line));
            }

            if (toResolution.Level is null)
            {
                violations.Add(catalog.CreateUnclassifiedViolation(toResolution, edge.Line));
            }

            throw new LevelingViolationException(violations);
        }

        var from = fromResolution.Level.Value;
        var to = toResolution.Level.Value;
        var policy = catalog.Policy;

        return new ReferenceCheck(
            from,
            to,
            policy.IsReferenceAllowed(from, to),
            LevelFacts.Rank(from) > LevelFacts.Rank(to),
            policy.IsIntermediateSkip(from, to),
            fromResolution.RuleId ?? "(unclassified)",
            toResolution.RuleId ?? "(unclassified)");
    }

    /// <summary>批量判定，仅返回违规（豁免与逃生阀计数被丢弃；需要计数请用 <see cref="CheckWithReport"/>）。</summary>
    public static IReadOnlyList<LevelingViolation> Check(
        LevelCatalog catalog,
        IEnumerable<ReferenceEdge> edges)
        => CheckWithReport(catalog, edges).Violations;

    /// <summary>
    /// 批量判定并返回完整报告：违规 + 每条豁免的消耗/剩余 + 逃生阀生效次数。
    /// <para>豁免按声明顺序消费，每条最多 <see cref="ReferenceWaiver.MaxUses"/> 次；
    /// 用尽后该边恢复为 <c>G-003</c> Error。</para>
    /// </summary>
    public static ReferenceCheckReport CheckWithReport(
        LevelCatalog catalog,
        IEnumerable<ReferenceEdge> edges)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(edges);

        var policy = catalog.Policy;
        var violations = new List<LevelingViolation>();
        var waiverStates = catalog.Spec.EffectiveWaivers
            .Select(waiver => new WaiverState(
                waiver,
                LevelPath.CanonicalPattern(waiver.From, catalog.Spec.Root),
                LevelPath.CanonicalPattern(waiver.To, catalog.Spec.Root)))
            .ToList();
        var escapeHatchUses = 0;

        foreach (var edge in edges)
        {
            var fromResolution = catalog.Resolve(edge.FromFile);
            var toResolution = catalog.Resolve(edge.ToFile);
            var canonicalFrom = LevelPath.Canonical(edge.FromFile, catalog.Spec.Root);
            var canonicalTo = LevelPath.Canonical(edge.ToFile, catalog.Spec.Root);

            if (fromResolution.Level is null)
            {
                violations.Add(catalog.CreateUnclassifiedViolation(fromResolution, edge.Line));
                continue;
            }

            if (toResolution.Level is null)
            {
                violations.Add(catalog.CreateUnclassifiedViolation(toResolution, edge.Line));
                continue;
            }

            var from = fromResolution.Level.Value;
            var to = toResolution.Level.Value;
            var directionRuleId = $"{fromResolution.RuleId}=>{toResolution.RuleId}";

            if (LevelFacts.Rank(from) > LevelFacts.Rank(to))
            {
                var waiver = FindWaiver(waiverStates, canonicalFrom, canonicalTo, out var state);
                if (state is not null)
                {
                    state.Used++;
                    violations.Add(new LevelingViolation(
                        LevelingCodes.WaiverApplied,
                        LevelingViolationKind.WaiverApplied,
                        LevelingSeverity.Warning,
                        waiver!.RuleId,
                        edge.FromFile,
                        edge.Line,
                        $"反向依赖被豁免：{LevelFacts.Name(from)} → {LevelFacts.Name(to)}"
                        + $"（{edge.ToFile}）；理由：{waiver.Reason}；"
                        + $"用量 {state.Used}/{state.Waiver.MaxUses}（剩余 {state.Remaining}）",
                        from));
                    continue;
                }

                if (policy.AllowReverseDependency)
                {
                    escapeHatchUses++;
                    violations.Add(new LevelingViolation(
                        LevelingCodes.EscapeHatchApplied,
                        LevelingViolationKind.EscapeHatchApplied,
                        LevelingSeverity.Warning,
                        $"{directionRuleId}|escape-hatch",
                        edge.FromFile,
                        edge.Line,
                        $"逃生阀 AllowReverseDependency=true 放行反向依赖："
                        + $"{LevelFacts.Name(from)} → {LevelFacts.Name(to)}（{edge.ToFile}）；"
                        + $"本次累计 {escapeHatchUses} 条（不静默）",
                        from));
                    continue;
                }

                violations.Add(new LevelingViolation(
                    LevelingCodes.ReverseDependency,
                    LevelingViolationKind.ReverseDependency,
                    LevelingSeverity.Error,
                    FindExhaustedWaiverNote(waiverStates, canonicalFrom, canonicalTo) ?? directionRuleId,
                    edge.FromFile,
                    edge.Line,
                    $"反向依赖：{LevelFacts.Name(from)} → {LevelFacts.Name(to)}（{edge.ToFile}）；"
                    + "高级别不得依赖低级别（需按边豁免或显式逃生阀）",
                    from));
                continue;
            }

            if (policy.FlagIntermediateSkip && policy.IsIntermediateSkip(from, to))
            {
                violations.Add(new LevelingViolation(
                    LevelingCodes.LevelSkipReference,
                    LevelingViolationKind.LevelSkipReference,
                    LevelingSeverity.Warning,
                    directionRuleId,
                    edge.FromFile,
                    edge.Line,
                    $"跨级引用：{LevelFacts.Name(from)} → {LevelFacts.Name(to)} 跳过中间级别（{edge.ToFile}）",
                    from));
            }
        }

        var usages = waiverStates
            .Select(static s => new WaiverUsage(
                s.Waiver.RuleId,
                s.Waiver.From,
                s.Waiver.To,
                s.Used,
                s.Waiver.MaxUses,
                s.Remaining,
                s.Remaining <= 0))
            .ToArray();

        var remaining = 0L;
        foreach (var usage in usages)
        {
            remaining += usage.Remaining;
        }

        return new ReferenceCheckReport(
            violations,
            usages,
            remaining > int.MaxValue ? int.MaxValue : (int)remaining,
            escapeHatchUses);
    }

    private static ReferenceWaiver? FindWaiver(
        IReadOnlyList<WaiverState> states,
        string fromPath,
        string toPath,
        out WaiverState? matchedState)
    {
        foreach (var state in states)
        {
            if (state.Remaining <= 0)
            {
                continue;
            }

            if (state.Matches(fromPath, toPath))
            {
                matchedState = state;
                return state.Waiver;
            }
        }

        matchedState = null;
        return null;
    }

    private static string? FindExhaustedWaiverNote(
        IReadOnlyList<WaiverState> states,
        string fromPath,
        string toPath)
    {
        foreach (var state in states)
        {
            if (state.Matches(fromPath, toPath))
            {
                return $"{state.Waiver.RuleId}|exhausted";
            }
        }

        return null;
    }

    private sealed class WaiverState
    {
        public WaiverState(ReferenceWaiver waiver, string fromPattern, string toPattern)
        {
            Waiver = waiver;
            FromPattern = fromPattern;
            ToPattern = toPattern;
        }

        public ReferenceWaiver Waiver { get; }

        private string FromPattern { get; }

        private string ToPattern { get; }

        public int Used { get; set; }

        public int Remaining => Waiver.MaxUses == ReferenceWaiver.Unlimited
            ? int.MaxValue
            : Math.Max(0, Waiver.MaxUses - Used);

        public bool Matches(string fromPath, string toPath)
            => LevelPath.MatchesPattern(fromPath, FromPattern)
                && LevelPath.MatchesPattern(toPath, ToPattern);
    }
}
