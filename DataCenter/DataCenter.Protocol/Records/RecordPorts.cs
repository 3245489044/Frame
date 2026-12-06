using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DataCenter.Protocol.Records;

public interface IRecordQuerySource
{
    Task<RecordPage> QueryAsync(RecordQuery query, CancellationToken ct = default);
}

public sealed record RecordDetail(
    RecordId Id,
    string DisplayKey,
    IReadOnlyDictionary<string, string?> Fields,
    string? DocumentText,
    string? Revision,
    RecordCapabilities AllowedActions);

public interface IRecordDetailSource
{
    Task<RecordDetail?> ReadAsync(RecordId id, CancellationToken ct = default);
}

public enum RecordMutationKind
{
    Create,
    Update,
    Delete
}

public sealed record RecordMutation(
    RecordMutationKind Kind,
    RecordId Id,
    string? DocumentText,
    IReadOnlyDictionary<string, string?>? Fields,
    string? ExpectedRevision,
    string? IdempotencyKey,
    string Actor = "ui");

public enum RecordCommitStatus
{
    Committed,
    Replayed,
    Accepted,
    Rejected,
    NotFound,
    Conflict,
    ValidationFailed,
    Undecidable
}

public sealed record RecordCommitItem(
    RecordId Id,
    RecordCommitStatus Status,
    string? Message,
    string? Revision);

public sealed record RecordCommitReceipt(
    bool Ok,
    bool Complete,
    IReadOnlyList<RecordCommitItem> Items,
    string? QueryRevision,
    string? Message);

public interface IRecordCommitPort
{
    Task<RecordCommitReceipt> CommitAsync(
        IReadOnlyList<RecordMutation> mutations,
        CancellationToken ct = default);
}
