namespace Share.Frameworks.Operations;

/// <summary>Host 的执行段（与装配段分离；本段只做「跑 + 裁决 + 封账」）。</summary>
public sealed partial class OperationHost
{
    private async Task<CompletedOutcome> RunGuardedAsync(OperationState state)
    {
        var lease = state.Lease;
        try
        {
            var outcome = await RunCoreAsync(state, lease.Token).ConfigureAwait(false);
            lease.Budget.Complete();
            WriteSealed(lease, outcome);
            return outcome;
        }
        catch (OperationCanceledException)
        {
            var reason = lease.Budget.Scope.Reason ?? Modules.Threading.TerminationReason.Cancelled;
            var outcome = CompletedOutcome.Of(
                state.OperationId,
                OperationVerdicts.Inconclusive,
                reason,
                lease.Heartbeat.Snapshot().Counts,
                detail: $"terminated:{reason}");
            WriteSealed(lease, outcome);
            return outcome;
        }
        catch (Exception ex)
        {
            // 契约违反/实现异常：终态必须是 error（禁空回复/禁静默）。
            lease.Write(OperationEventKinds.Abandoned, stage: "abandoned", detail: ex.GetType().Name);
            var outcome = CompletedOutcome.Of(
                state.OperationId,
                OperationVerdicts.Error,
                lease.Budget.Scope.Reason,
                lease.Heartbeat.Snapshot().Counts,
                detail: ex.Message);
            WriteSealed(lease, outcome);
            return outcome;
        }
        finally
        {
            _watchdog?.Untrack(state.OperationId);
            _leases.TryRemove(state.OperationId, out _);
            _inflight.TryRemove(state.OperationId, out _);
            state.Cancellation.Dispose();
            await lease.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<CompletedOutcome> RunCoreAsync(OperationState state, CancellationToken ct)
    {
        var lease = state.Lease;
        var descriptor = state.Descriptor;

        // 凭证（R9）：缺失不静默放行。
        if (!descriptor.HasEnvelope)
        {
            lease.Write(OperationEventKinds.Rejected, stage: "envelope-missing");
            if (_options.Mode == OperationsMode.Enforce)
                return CompletedOutcome.Of(state.OperationId, OperationVerdicts.Skip, detail: "envelope-missing");
        }

        // 能力据（P5）：声明 ≠ 可执行。
        var declaration = state.Provider.Declare();
        var required = descriptor.Capability;
        if (required is not null)
        {
            var receipt = declaration.ReceiptFor(required.Name);
            lease.ReportCapability(receipt);

            var denied = required.Requirement == CapabilityRequirement.Required && !receipt.IsExecutable;
            if (denied && _options.Mode == OperationsMode.Enforce)
            {
                return CompletedOutcome.Of(
                    state.OperationId,
                    OperationVerdicts.Skip,
                    detail: $"capability-not-executable:{required.Name}");
            }
        }

        lease.ReportStage("execute");
        var result = await state.Provider.ExecuteAsync(descriptor, lease, ct).ConfigureAwait(false);

        var outcome = result switch
        {
            CompletedOutcome completed => completed,
            // 同步路径返回「已受理」属契约违反（I-3）：不得当完成。
            AcceptedReceipt accepted => throw new InvalidOperationException(
                $"同步路径返回了 AcceptedReceipt（{accepted.OperationId}）：受理≠完成，Provider 必须返回 CompletedOutcome。"),
            _ => throw new InvalidOperationException($"未登记的终态类型：{result?.GetType().Name ?? "<null>"}。"),
        };

        // 声明承担三数判据的 kind（profile.ledger=execution）必须带齐四列；缺列即 Error，禁由 0 兜底伪造恒等。
        if (state.Profile.UsesExecutionLedger && !HasLedgerCounts(outcome.Counts))
        {
            lease.Write(OperationEventKinds.Rejected, stage: "ledger-counts-missing");
            return CompletedOutcome.Of(
                state.OperationId,
                OperationVerdicts.Error,
                detail: "ledger-counts-missing");
        }

        return outcome;
    }

    private static bool HasLedgerCounts(IReadOnlyDictionary<string, long> counts)
        => counts.ContainsKey("declared")
           && counts.ContainsKey("executed")
           && counts.ContainsKey("skipped")
           && counts.ContainsKey("unexecuted");

    private static void WriteSealed(OperationLease lease, CompletedOutcome outcome)
    {
        // 三数之外附预算归因（RED-4：BudgetTrace 必须有消费点；随 sealed 行一次落盘）。
        var counts = new Dictionary<string, long>(outcome.Counts, StringComparer.Ordinal);
        var trace = lease.Budget.Snapshot();
        counts["budget_declared_ms"] = (long)trace.DeclaredTotal.TotalMilliseconds;
        counts["budget_remaining_ms"] = trace.HasDeadline ? (long)Math.Max(0, trace.Remaining.TotalMilliseconds) : -1;
        counts["budget_children"] = trace.ChildCount;
        counts["budget_expired"] = trace.Expired ? 1 : 0;

        lease.Write(
            OperationEventKinds.Sealed,
            stage: "sealed",
            detail: outcome.Detail is null ? outcome.Verdict : $"{outcome.Verdict}:{outcome.Detail}",
            counts: counts);
    }
}
