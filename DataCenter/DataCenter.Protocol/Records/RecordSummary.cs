using System.Collections.Generic;

namespace DataCenter.Protocol.Records;

/// <summary>数据库记录摘要；仅供 Records 适配与编辑面使用，不是通用视图行模型。</summary>
public sealed record RecordSummary(
    RecordId Id,
    string DisplayKey,
    IReadOnlyDictionary<string, string?> Values,
    string? Group = null,
    string? Revision = null);
