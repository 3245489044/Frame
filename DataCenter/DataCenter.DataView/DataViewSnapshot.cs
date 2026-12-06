using System;
using System.Collections.Generic;
using DataCenter.Protocol.Records;

namespace DataCenter.DataView;

public sealed record DataViewSnapshot(
    DataViewState State,
    RecordPage Page,
    IReadOnlySet<RecordId> Selected,
    IReadOnlyList<RecordDomainDescriptor> Domains,
    bool IsStale = false)
{
    public bool IsEmpty => (Page.Status == RecordReadStatus.Empty || Page.Status == RecordReadStatus.Ok)
        && Page.TotalCount == 0;
}
