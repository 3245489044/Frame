using System;

namespace Plate.Distill;

public sealed record ProposalDecisionOutcome(bool Ok, string? Error, string NextStatus);

/// <summary>通用提案决策状态转移规划（accept/apply/reject/rollback）；具体执行与副作用由调用方保持。</summary>
public static class ProposalDecisionRules
{
    public static ProposalDecisionOutcome Plan(
        string currentStatus, string decision, string riskTier, string? actor, ActorPolicy actorPolicy)
    {
        var normalizedDecision = (decision ?? string.Empty).Trim().ToLowerInvariant();
        var tier = (riskTier ?? "L2").ToUpperInvariant();
        string nextStatus;
        if (normalizedDecision is "accept" or "approve")
        {
            if (currentStatus != "proposed")
                return new(false, "proposal_not_proposed:" + currentStatus, string.Empty);
            if (tier is "L1" or "L2" && actorPolicy.IsAutomated(actor))
                return new(false, tier.ToLowerInvariant() + "_human_approval_required", string.Empty);
            nextStatus = "accepted";
        }
        else if (normalizedDecision == "apply")
        {
            if (currentStatus != "accepted")
                return new(false, "proposal_not_accepted:" + currentStatus, string.Empty);
            if (tier is "L1" or "L2" && actorPolicy.IsAutomated(actor))
                return new(false, tier.ToLowerInvariant() + "_human_approval_required", string.Empty);
            nextStatus = "applied";
        }
        else if (normalizedDecision == "reject")
        {
            if (currentStatus is not ("proposed" or "accepted"))
                return new(false, "proposal_not_decidable:" + currentStatus, string.Empty);
            nextStatus = "rejected";
        }
        else if (normalizedDecision is "rollback" or "rollback-apply")
        {
            if (currentStatus is not ("accepted" or "applied"))
                return new(false, "proposal_not_rollbackable:" + currentStatus, string.Empty);
            if (tier is "L1" or "L2" && actorPolicy.IsAutomated(actor))
                return new(false, tier.ToLowerInvariant() + "_human_approval_required", string.Empty);
            nextStatus = "rolledback";
        }
        else
        {
            return new(false, "unknown_decision:" + normalizedDecision, string.Empty);
        }

        if (!ApprovalWorkflow.CanTransitionProposal(currentStatus, nextStatus))
            return new(false, $"invalid_transition:{currentStatus}->{nextStatus}", string.Empty);
        return new(true, null, nextStatus);
    }
}
