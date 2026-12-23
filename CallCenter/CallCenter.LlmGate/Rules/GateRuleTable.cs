using CallCenter.LlmGate.Model;

namespace CallCenter.LlmGate.Rules;

/// <summary>
/// 默认 Allow、首条命中即裁决的规则表（§6.1）。判据只读结构事实。
/// </summary>
public sealed class GateRuleTable
{
    private readonly Func<GateOptions> _optionsProvider;

    public GateRuleTable(GateOptions options)
        : this(CreateProvider(options))
    {
    }

    public GateRuleTable(Func<GateOptions> optionsProvider)
    {
        _optionsProvider = optionsProvider ?? throw new ArgumentNullException(nameof(optionsProvider));
    }

    private static Func<GateOptions> CreateProvider(GateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return () => options;
    }

    public GateRuleResult Evaluate(GateContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var options = _optionsProvider();

        // 1. kill switch
        if (ctx.Halted)
        {
            return GateRuleResult.Deny(RuleIds.Halt, ReasonCodes.Halted,
                "LlmGate 已 Halt：全局拦截生效（可在窗口 Resume 恢复）");
        }

        // 2. 递归跳数
        if (ctx.Hop >= options.MaxHop)
        {
            return GateRuleResult.Deny(RuleIds.Hop, ReasonCodes.DenyHop,
                $"递归跳数超限：hop={ctx.Hop} ≥ {options.MaxHop}");
        }

        // 3. 指纹循环
        if (ctx.FingerprintCountInWindow >= options.LoopRepeat)
        {
            var nth = ctx.FingerprintCountInWindow + 1;
            return GateRuleResult.Deny(RuleIds.Loop, ReasonCodes.DenyLoop,
                $"同一请求指纹在 {options.LoopWindowSec}s 内第 {nth} 次出现（阈值 {options.LoopRepeat}）");
        }

        // 4. 速率
        if (ctx.SessionCallsLastMinute >= options.CallsPerMinute)
        {
            return GateRuleResult.Deny(RuleIds.Rate, ReasonCodes.DenyRate,
                $"单会话每分钟调用数 {ctx.SessionCallsLastMinute} ≥ {options.CallsPerMinute}");
        }

        // 5. 使用身份（严格模式禁止 clientId-fallback 合桶）
        if (options.UseKeyRequired && ctx.UseIdentityMissing)
        {
            return GateRuleResult.Deny(RuleIds.UseIdentity, ReasonCodes.DenyUseIdentity,
                "缺少 use 身份：需提供 taskKey/runId/sessionId（X-Llm-Task / X-Agent-Task-Key / X-Agent-Run-Id / X-Llm-Session）");
        }

        // 6. 单次输入字符预检（调用方声明上限；直接拒绝，不进入 hold 等待）
        if (ctx.MaxInputCharsPerCall is int maxInputChars && maxInputChars > 0 && ctx.TotalChars > maxInputChars)
        {
            return GateRuleResult.Deny(RuleIds.Manual, ReasonCodes.DenyInputChars,
                $"单次请求输入字符 {ctx.TotalChars} > 预算上限 {maxInputChars}");
        }

        // 6-8. 成本与 token 预算（仅已知金额求和；未知数单列，不当 0）；调用方声明上限只能收紧，不能放宽全局上限。
        var unknownNote = ctx.UnknownCostCount > 0 ? $"（另有 {ctx.UnknownCostCount} 条未知）" : string.Empty;
        if (options.SessionCostUsd > 0 && ctx.SessionCostUsd is { } session && session > options.SessionCostUsd)
        {
            return GateRuleResult.Deny(RuleIds.CostSession, ReasonCodes.DenyCost,
                $"会话累计成本 {session:0.######} > {options.SessionCostUsd:0.######}{unknownNote}");
        }

        var effectiveUseCost = EffectiveLimit(options.UseCostUsd, ctx.MaxRunCostUsd ?? 0m);
        var hasCallerCostCap = ctx.MaxRunCostUsd is > 0m;
        var priorUseCost = ctx.UseCostUsd ?? 0m;
        var projectedCost = hasCallerCostCap
            ? (ctx.RunCostUsd ?? priorUseCost) + (ctx.PriceKnown && ctx.EstimatedCostUsd is { } projectedEstimate && projectedEstimate > 0m
                ? projectedEstimate
                : 0m)
            : priorUseCost;
        if (effectiveUseCost > 0 && (hasCallerCostCap || ctx.UseCostUsd is not null) && projectedCost > effectiveUseCost)
        {
            return GateRuleResult.Deny(RuleIds.CostTask, ReasonCodes.DenyCost,
                $"本次使用累计成本约 {projectedCost:0.######} > {effectiveUseCost:0.######}{unknownNote}");
        }

        var effectiveUseTokens = EffectiveLimit(options.UseTokens, ctx.MaxRunTokens ?? 0L);
        var hasCallerTokenCap = ctx.MaxRunTokens is > 0L;
        var priorUseTokens = ctx.UseTokens ?? 0L;
        var estimatedInputTokens = hasCallerTokenCap && ctx.TotalChars > 0 ? (ctx.TotalChars + 3L) / 4L : 0L;
        var projectedTokens = hasCallerTokenCap
            ? (ctx.RunTokens ?? priorUseTokens) + estimatedInputTokens
            : priorUseTokens;
        if (effectiveUseTokens > 0 && (hasCallerTokenCap || ctx.UseTokens is not null) && projectedTokens > effectiveUseTokens)
        {
            return GateRuleResult.Deny(RuleIds.TokensTask, ReasonCodes.DenyTaskTokens,
                $"本次使用累计 token 约 {projectedTokens:N0} > {effectiveUseTokens:N0}");
        }

        // 9. 人工闸：预估成本达阈值 ∨ 模型无定价（调用方只能收紧，不能放宽全局下限）
        var holdUnknownModel = options.HoldUnknownModel || (ctx.HoldUnknownModel ?? false);
        if (!ctx.PriceKnown && holdUnknownModel)
        {
            return GateRuleResult.Hold(RuleIds.Manual, ReasonCodes.HoldUnknownModel,
                "模型无定价（成本未知），转人工放行");
        }

        var effectiveHoldCost = EffectiveLimit(options.HoldCostUsd, ctx.HoldCostUsd ?? 0m);
        if (ctx.EstimatedCostUsd is { } estimate && effectiveHoldCost > 0m && estimate >= effectiveHoldCost)
        {
            return GateRuleResult.Hold(RuleIds.Manual, ReasonCodes.HoldCost,
                $"预估成本 ≈ {estimate:0.######} ≥ {effectiveHoldCost:0.######}，转人工放行");
        }

        // 10. 默认放行
        return GateRuleResult.Allow();
    }

    private static decimal EffectiveLimit(decimal global, decimal caller)
        => global > 0m && caller > 0m ? Math.Min(global, caller)
            : caller > 0m ? caller : global;

    private static long EffectiveLimit(long global, long caller)
        => global > 0L && caller > 0L ? Math.Min(global, caller)
            : caller > 0L ? caller : global;
}
