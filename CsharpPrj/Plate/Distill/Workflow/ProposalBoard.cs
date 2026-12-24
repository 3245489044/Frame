using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using static Plate.Distill.JsonNodeAccess;

namespace Plate.Distill;

public sealed record ProposalBoardCounts(
    int Proposed,
    int Accepted,
    int Applied,
    int RolledBack,
    int Rejected,
    int VerifyDue);

public sealed record DueProposal(string RunId, string ProposalId);

/// <summary>提案看板聚合：按格式标记筛选文档、统计状态并列出到期复验项。</summary>
public static class ProposalBoard
{
    public static ProposalBoardCounts Summarize(
        IEnumerable<JsonObject?> records, string format, DateTimeOffset now)
    {
        var proposed = 0;
        var accepted = 0;
        var applied = 0;
        var rolledBack = 0;
        var rejected = 0;
        var verifyDue = 0;
        foreach (var record in records)
        {
            if (record is null || !string.Equals(Text(record["format"]), format, StringComparison.Ordinal))
                continue;
            if (record["proposals"] is not JsonArray items) continue;
            foreach (var item in items.OfType<JsonObject>())
            {
                switch (Text(item["status"]) ?? string.Empty)
                {
                    case "proposed":
                        proposed++;
                        break;
                    case "accepted":
                        accepted++;
                        if (ApprovalWorkflow.IsNextCheckDue(Text(item["nextCheckAtUtc"]), now)) verifyDue++;
                        break;
                    case "applied":
                        applied++;
                        break;
                    case "rolledback":
                        rolledBack++;
                        break;
                    case "rejected":
                        rejected++;
                        break;
                }
            }
        }
        return new ProposalBoardCounts(proposed, accepted, applied, rolledBack, rejected, verifyDue);
    }

    public static IReadOnlyList<DueProposal> ListDue(
        IEnumerable<JsonObject?> records, string format, DateTimeOffset now, int limit = 20)
    {
        var due = new List<DueProposal>();
        var cap = Math.Max(1, limit);
        foreach (var record in records)
        {
            if (due.Count >= cap) break;
            if (record is null || !string.Equals(Text(record["format"]), format, StringComparison.Ordinal))
                continue;
            var runId = Text(record["runId"]);
            if (string.IsNullOrWhiteSpace(runId) || record["proposals"] is not JsonArray items) continue;
            foreach (var item in items.OfType<JsonObject>())
            {
                if (!string.Equals(Text(item["status"]), "accepted", StringComparison.Ordinal))
                    continue;
                if (!ApprovalWorkflow.IsNextCheckDue(Text(item["nextCheckAtUtc"]), now)) continue;
                var proposalId = Text(item["id"]);
                if (string.IsNullOrWhiteSpace(proposalId)) continue;
                due.Add(new DueProposal(runId!, proposalId!));
                if (due.Count >= cap) break;
            }
        }
        return due;
    }
}
