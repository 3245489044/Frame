using System;
using System.Collections.Generic;
using System.Linq;
using DataCenter.Protocol.Records;

namespace DataCenter.DataEdit;

public sealed record RecordFieldError(string Field, string Code, string Message);

public enum DataEditStatus
{
    None,
    Opened,
    NotFound,
    Unavailable,
    ValidationFailed,
    DraftReverted,
    Unchanged,
    Dirty,
    Saving,
    Saved,
    Accepted,
    Rejected,
    Conflict,
    Undecidable,
    ConfirmationRequired,
    Committed,
    PartialFailure,
    Canceled
}

public sealed record DataEditResult(
    DataEditStatus Status,
    string? Message = null,
    RecordCommitReceipt? Receipt = null)
{
    public static DataEditResult Of(DataEditStatus status, string? message = null)
        => new(status, message);
}

/// <summary>一条记录的编辑草稿；文档与字段是同一草稿的两种投影，不各自另存真源。</summary>
public sealed class RecordDraft
{
    private readonly Dictionary<string, string?> _currentFields;

    public RecordId Id { get; }
    public string DisplayKey { get; }
    public string? BaselineDocument { get; private set; }
    public string? CurrentDocument { get; set; }
    public string? ExpectedRevision { get; set; }
    public IReadOnlyDictionary<string, string?> BaselineFields { get; private set; }
    public IReadOnlyDictionary<string, string?> CurrentFields => _currentFields;
    public IReadOnlyList<RecordFieldError> Errors => _errors;
    public RecordCapabilities AllowedActions { get; }

    private readonly List<RecordFieldError> _errors = new();

    public RecordDraft(RecordDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        Id = detail.Id;
        DisplayKey = detail.DisplayKey;
        BaselineDocument = detail.DocumentText;
        CurrentDocument = detail.DocumentText;
        ExpectedRevision = detail.Revision;
        BaselineFields = new Dictionary<string, string?>(detail.Fields, StringComparer.Ordinal);
        _currentFields = new Dictionary<string, string?>(detail.Fields, StringComparer.Ordinal);
        AllowedActions = detail.AllowedActions;
    }

    public bool IsDirty
        => !string.Equals(BaselineDocument, CurrentDocument, StringComparison.Ordinal)
        || !FieldsEqual(BaselineFields, _currentFields);

    public void UpdateDocument(string? document)
    {
        CurrentDocument = document;
        _errors.Clear();
    }

    public bool UpdateField(string name, string? value, IReadOnlySet<string>? readOnlyFields = null)
    {
        if (readOnlyFields is not null && readOnlyFields.Contains(name)) return false;
        _currentFields[name] = value;
        _errors.Clear();
        return true;
    }

    public void Revert()
    {
        CurrentDocument = BaselineDocument;
        _currentFields.Clear();
        foreach (var pair in BaselineFields) _currentFields[pair.Key] = pair.Value;
        _errors.Clear();
    }

    public void SetErrors(IEnumerable<RecordFieldError> errors)
    {
        _errors.Clear();
        _errors.AddRange(errors);
    }

    public void AcceptCommitted(string? document, IReadOnlyDictionary<string, string?>? fields, string? revision)
    {
        BaselineDocument = document ?? CurrentDocument;
        CurrentDocument = BaselineDocument;
        if (fields is not null)
        {
            BaselineFields = new Dictionary<string, string?>(fields, StringComparer.Ordinal);
            _currentFields.Clear();
            foreach (var pair in fields) _currentFields[pair.Key] = pair.Value;
        }
        else
        {
            BaselineFields = new Dictionary<string, string?>(_currentFields, StringComparer.Ordinal);
        }

        if (!string.IsNullOrWhiteSpace(revision)) ExpectedRevision = revision;
        _errors.Clear();
    }

    private static bool FieldsEqual(
        IReadOnlyDictionary<string, string?> left,
        IReadOnlyDictionary<string, string?> right)
    {
        if (left.Count != right.Count) return false;
        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out var value)
                || !string.Equals(pair.Value, value, StringComparison.Ordinal)) return false;
        }
        return true;
    }
}
