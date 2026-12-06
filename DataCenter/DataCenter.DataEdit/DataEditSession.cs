using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DataCenter.Protocol.Records;

namespace DataCenter.DataEdit;

/// <summary>单条记录的编辑会话；不持有列表查询、页码、筛选或 DataView 状态。</summary>
public sealed class DataEditSession
{
    private readonly IRecordDetailSource _reader;
    private readonly IRecordCommitPort _committer;
    private readonly RecordCatalog? _catalog;
    private string? _idempotencyKey;
    private string? _idempotencyFingerprint;
    private bool _documentTouched;
    private bool _fieldsTouched;

    public RecordDraft? Current { get; private set; }
    public DataEditStatus Status { get; private set; } = DataEditStatus.None;
    public bool IsSaving { get; private set; }

    public DataEditSession(
        IRecordDetailSource reader,
        IRecordCommitPort committer,
        RecordCatalog? catalog = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _committer = committer ?? throw new ArgumentNullException(nameof(committer));
        _catalog = catalog;
    }

    public async Task<DataEditResult> OpenAsync(RecordId id, CancellationToken ct = default)
    {
        try
        {
            var detail = await _reader.ReadAsync(id, ct).ConfigureAwait(false);
            if (detail is null)
            {
                Current = null;
                Status = DataEditStatus.NotFound;
                return DataEditResult.Of(Status, "record-not-found");
            }

            Current = new RecordDraft(detail);
            ResetIntent();
            Status = DataEditStatus.Opened;
            return DataEditResult.Of(Status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Status = DataEditStatus.Unavailable;
            return DataEditResult.Of(Status, ex.GetType().Name + ": " + ex.Message);
        }
    }

    public void Close()
    {
        Current = null;
        ResetIntent();
        Status = DataEditStatus.None;
    }

    public DataEditResult UpdateDocument(string? document)
    {
        if (Current is null) return DataEditResult.Of(DataEditStatus.NotFound, "no-open-record");
        Current.UpdateDocument(document);
        _documentTouched = true;
        Status = DataEditStatus.Dirty;
        return DataEditResult.Of(Status);
    }

    public DataEditResult UpdateField(string name, string? value)
    {
        if (Current is null) return DataEditResult.Of(DataEditStatus.NotFound, "no-open-record");
        var descriptor = FindFieldDescriptor(Current.Id.Domain, name);
        if (descriptor is { ReadOnly: true })
            return DataEditResult.Of(DataEditStatus.Rejected, "field-readonly:" + name);
        if (!Current.UpdateField(name, value, null))
            return DataEditResult.Of(DataEditStatus.Rejected, "field-readonly:" + name);
        _fieldsTouched = true;
        Status = DataEditStatus.Dirty;
        return DataEditResult.Of(Status);
    }

    public DataEditResult Revert()
    {
        if (Current is null) return DataEditResult.Of(DataEditStatus.NotFound, "no-open-record");
        Current.Revert();
        _documentTouched = false;
        _fieldsTouched = false;
        ResetIntent();
        Status = DataEditStatus.DraftReverted;
        return DataEditResult.Of(Status);
    }

    public IReadOnlyList<RecordFieldError> Validate()
    {
        var errors = new List<RecordFieldError>();
        if (Current is null) return errors;

        var descriptor = _catalog?.Find(Current.Id.Domain);
        if (descriptor?.DocumentFormat == RecordDocumentFormat.Json
            && !string.IsNullOrWhiteSpace(Current.CurrentDocument))
        {
            try
            {
                using var document = JsonDocument.Parse(Current.CurrentDocument);
                if (document.RootElement.ValueKind is JsonValueKind.Undefined)
                    errors.Add(new RecordFieldError("$", "json-invalid", "JSON document is undefined."));
            }
            catch (JsonException ex)
            {
                errors.Add(new RecordFieldError("$", "json-invalid", ex.Message));
            }
        }

        foreach (var field in descriptor?.Fields ?? Array.Empty<RecordFieldDescriptor>())
        {
            if (field.Required
                && (!Current.CurrentFields.TryGetValue(field.Name, out var value)
                    || string.IsNullOrWhiteSpace(value)))
            {
                errors.Add(new RecordFieldError(field.Name, "required", field.Label + " is required."));
            }
        }

        Current.SetErrors(errors);
        return errors;
    }

    public async Task<DataEditResult> SaveAsync(CancellationToken ct = default)
    {
        if (Current is null) return DataEditResult.Of(DataEditStatus.NotFound, "no-open-record");
        if (IsSaving) return DataEditResult.Of(DataEditStatus.Saving, "save-already-in-progress");
        if (!CanUpdate(Current)) return DataEditResult.Of(DataEditStatus.Rejected, "update-not-allowed");

        var errors = Validate();
        if (errors.Count > 0)
        {
            Status = DataEditStatus.ValidationFailed;
            return DataEditResult.Of(Status, errors[0].Message);
        }

        if (!Current.IsDirty && _idempotencyKey is null)
        {
            Status = DataEditStatus.Unchanged;
            return DataEditResult.Of(Status);
        }

        var mutation = BuildUpdate();
        var fingerprint = Fingerprint(mutation);
        if (_idempotencyKey is null || !string.Equals(fingerprint, _idempotencyFingerprint, StringComparison.Ordinal))
        {
            _idempotencyKey = NewIdempotencyKey(Current.Id, fingerprint);
            _idempotencyFingerprint = fingerprint;
            mutation = mutation with { IdempotencyKey = _idempotencyKey };
        }
        else
        {
            mutation = mutation with { IdempotencyKey = _idempotencyKey };
        }

        IsSaving = true;
        Status = DataEditStatus.Saving;
        try
        {
            var receipt = await _committer.CommitAsync(new[] { mutation }, ct).ConfigureAwait(false);
            var item = receipt.Items.FirstOrDefault(i => i.Id == Current.Id)
                ?? receipt.Items.FirstOrDefault();
            var status = item?.Status ?? (receipt.Ok ? RecordCommitStatus.Committed : RecordCommitStatus.Rejected);
            switch (status)
            {
                case RecordCommitStatus.Committed:
                case RecordCommitStatus.Replayed:
                    Current.AcceptCommitted(mutation.DocumentText, mutation.Fields, item?.Revision);
                    ResetIntent();
                    Status = DataEditStatus.Saved;
                    return new DataEditResult(Status, item?.Message, receipt);
                case RecordCommitStatus.Accepted:
                    Status = DataEditStatus.Accepted;
                    return new DataEditResult(Status, item?.Message, receipt);
                case RecordCommitStatus.Conflict:
                    Status = DataEditStatus.Conflict;
                    return new DataEditResult(Status, item?.Message, receipt);
                case RecordCommitStatus.NotFound:
                    Status = DataEditStatus.NotFound;
                    return new DataEditResult(Status, item?.Message, receipt);
                case RecordCommitStatus.ValidationFailed:
                    Status = DataEditStatus.ValidationFailed;
                    return new DataEditResult(Status, item?.Message, receipt);
                case RecordCommitStatus.Undecidable:
                    Status = DataEditStatus.Undecidable;
                    return new DataEditResult(Status, item?.Message ?? "commit outcome unknown", receipt);
                default:
                    Status = DataEditStatus.Rejected;
                    return new DataEditResult(Status, item?.Message ?? receipt.Message, receipt);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 取消等待不等于服务端取消；保留同一意图，便于安全重试/查询。
            Status = DataEditStatus.Undecidable;
            throw;
        }
        catch (Exception ex)
        {
            Status = DataEditStatus.Undecidable;
            return DataEditResult.Of(Status, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private RecordMutation BuildUpdate()
    {
        // 只提交用户实际触碰的投影：打开详情时同时装载 fields/document，
        // 不能仅因描述符声明了字段就把未编辑的文档改成 null。
        var fieldsMode = _fieldsTouched && !_documentTouched;
        return new RecordMutation(
            RecordMutationKind.Update,
            Current.Id,
            fieldsMode ? null : Current.CurrentDocument,
            fieldsMode ? new Dictionary<string, string?>(Current.CurrentFields) : null,
            Current.ExpectedRevision,
            null);
    }

    private bool CanUpdate(RecordDraft draft)
        => draft.AllowedActions.HasFlag(RecordCapabilities.Update)
            || (_catalog?.Find(draft.Id.Domain)?.Capabilities.HasFlag(RecordCapabilities.Update) ?? false);

    private RecordFieldDescriptor? FindFieldDescriptor(string domain, string name)
        => _catalog?.Find(domain)?.Fields.FirstOrDefault(f => f.Name == name);

    private void ResetIntent()
    {
        _idempotencyKey = null;
        _idempotencyFingerprint = null;
        _documentTouched = false;
        _fieldsTouched = false;
    }

    private static string Fingerprint(RecordMutation mutation)
    {
        var fields = mutation.Fields is null
            ? string.Empty
            : string.Join("\n", mutation.Fields.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => p.Key + "=" + p.Value));
        return mutation.Kind + "\n" + mutation.Id + "\n" + mutation.ExpectedRevision + "\n"
            + mutation.DocumentText + "\n" + fields;
    }

    private static string NewIdempotencyKey(RecordId id, string fingerprint)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(id + "\n" + fingerprint + "\n" + Guid.NewGuid()));
        return "record-" + Convert.ToHexString(bytes)[..24].ToLowerInvariant();
    }
}
