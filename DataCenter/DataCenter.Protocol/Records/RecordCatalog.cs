using System;
using System.Collections.Generic;
using System.Linq;

namespace DataCenter.Protocol.Records;

[Flags]
public enum RecordCapabilities
{
    None = 0,
    List = 1,
    Read = 2,
    Create = 4,
    Update = 8,
    Delete = 16,
    BatchDelete = 32,
    Revision = 64,
    StructuredFields = 128
}

public enum RecordFieldKind
{
    Text,
    Multiline,
    Number,
    Bool,
    Select,
    Json,
    Reference
}

public enum RecordDocumentFormat
{
    Text,
    Json
}

public sealed record RecordChoice(string Value, string Label);

public sealed record RecordFieldDescriptor(
    string Name,
    string Label,
    RecordFieldKind Kind,
    bool ReadOnly,
    bool Required,
    int Order,
    string? Editor = null,
    IReadOnlyList<RecordChoice>? Choices = null);

public sealed record RecordDomainDescriptor(
    string Domain,
    string DisplayName,
    RecordCapabilities Capabilities,
    IReadOnlyList<RecordFieldDescriptor> Fields,
    string? DefaultSort = null,
    int DefaultPageSize = 100,
    bool SupportsDocumentDraft = true,
    RecordDocumentFormat DocumentFormat = RecordDocumentFormat.Text);

/// <summary>域描述目录；未登记的域不等于自动获得写能力。</summary>
public sealed class RecordCatalog
{
    private readonly IReadOnlyDictionary<string, RecordDomainDescriptor> _domains;

    public RecordCatalog(IEnumerable<RecordDomainDescriptor> domains)
    {
        _domains = (domains ?? throw new ArgumentNullException(nameof(domains)))
            .ToDictionary(d => d.Domain, StringComparer.Ordinal);
    }

    public bool TryGet(string domain, out RecordDomainDescriptor descriptor)
        => _domains.TryGetValue(domain, out descriptor!);

    public RecordDomainDescriptor? Find(string domain)
        => TryGet(domain, out var descriptor) ? descriptor : null;

    public IReadOnlyList<RecordDomainDescriptor> FindAll()
        => _domains.Values.OrderBy(d => d.DisplayName, StringComparer.Ordinal).ToArray();
}
