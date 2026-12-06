using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DataCenter.Protocol.Records;

namespace DataCenter.DataEdit;

/// <summary>批量破坏性命令的两段确认与逐项回执；不依赖 DataView。</summary>
public sealed class DataEditBatchSession
{
    private readonly IRecordCommitPort _committer;

    public PendingBatch? PendingCommand { get; private set; }

    public DataEditBatchSession(IRecordCommitPort committer)
    {
        _committer = committer ?? throw new ArgumentNullException(nameof(committer));
    }

    public async Task<DataEditResult> RequestDeleteAsync(
        string command,
        IEnumerable<RecordId> ids,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var normalized = ids?.Distinct().ToArray() ?? Array.Empty<RecordId>();
        if (normalized.Length == 0)
            return DataEditResult.Of(DataEditStatus.Rejected, "no-records-selected");

        var samePending = PendingCommand is not null
            && PendingCommand.Command == command
            && PendingCommand.Ids.Count == normalized.Length
            && PendingCommand.Ids.ToHashSet().SetEquals(normalized);
        if (!samePending)
        {
            PendingCommand = new PendingBatch(command, normalized);
            return DataEditResult.Of(DataEditStatus.ConfirmationRequired,
                "confirmation-required:" + normalized.Length);
        }

        PendingCommand = null;
        var mutations = normalized.Select(id => new RecordMutation(
            RecordMutationKind.Delete, id, null, null, null,
            "batch-delete-" + command + "-" + StableIdentity(id))).ToArray();

        try
        {
            var receipt = await _committer.CommitAsync(mutations, ct).ConfigureAwait(false);
            var allCommitted = receipt.Items.Count == mutations.Length
                && receipt.Items.All(i => i.Status is RecordCommitStatus.Committed or RecordCommitStatus.Replayed);
            var status = receipt.Ok && receipt.Complete && allCommitted
                ? DataEditStatus.Committed
                : DataEditStatus.PartialFailure;
            return new DataEditResult(status, receipt.Message, receipt);
        }
        catch (Exception ex)
        {
            return DataEditResult.Of(DataEditStatus.Undecidable, ex.GetType().Name + ": " + ex.Message);
        }
    }

    public void Cancel() => PendingCommand = null;

    private static string StableIdentity(RecordId id)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(id.ToString())))[..16].ToLowerInvariant();

    public sealed record PendingBatch(string Command, IReadOnlyList<RecordId> Ids);
}
