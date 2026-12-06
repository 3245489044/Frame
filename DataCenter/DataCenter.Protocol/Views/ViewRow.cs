using System.Collections.Generic;

namespace DataCenter.Protocol.Views;

public static class ViewField
{
    public const string Id = "id";
    public const string DataSet = "dataSet";
    public const string Kind = "kind";
    public const string ParentId = "parentId";
    public const string DisplayKey = "displayKey";
    public const string Group = "group";
    public const string Revision = "revision";
}

/// <summary>
/// 通用视图行：不假设值都是字符串，也不把 Domain/RecordKey 强加给所有数据源。
/// Id 是数据源内稳定且唯一的行身份；父子关系与 Kind 仅描述可选形状。
/// </summary>
public sealed record ViewRow(
    string Id,
    string DataSet,
    string? Kind,
    string? ParentId,
    IReadOnlyDictionary<string, object?> Values,
    string? Payload,
    string? Revision);
