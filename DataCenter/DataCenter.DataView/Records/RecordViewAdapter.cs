using System;
using System.Collections.Generic;
using DataCenter.Protocol.Records;
using DataCenter.Protocol.Views;

namespace DataCenter.DataView.Records;

/// <summary>
/// 数据库记录与中立视图行的适配分区。记录身份仍供 DataEdit 使用；
/// 通用 DataView 只看到字符串 Id/DataSet 与类型化 Values。
/// </summary>
public static class RecordViewAdapter
{
    public static ViewRow ToViewRow(this RecordSummary record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in record.Values) values[pair.Key] = pair.Value;
        values[ViewField.DisplayKey] = record.DisplayKey;
        values[ViewField.Group] = record.Group;
        return new ViewRow(
            record.Id.ToString(),
            record.Id.Domain,
            null,
            null,
            values,
            null,
            record.Revision);
    }

    public static IEnumerable<ViewRow> ToViewRows(this IEnumerable<RecordSummary> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        foreach (var record in records) yield return record.ToViewRow();
    }

    public static RecordId ToRecordId(this ViewRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return RecordId.Parse(row.Id, row.DataSet);
    }
}
