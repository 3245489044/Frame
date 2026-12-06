using System.Collections.Generic;

namespace DataCenter.Protocol.Views;

public enum ViewSelectionMode
{
    None,
    Single,
    Multiple
}

public enum ViewSelectionScope
{
    None,
    Ids,
    Page,
    Query
}

/// <summary>
/// 选择范围。Query 表示“当前查询的全部匹配项”，ExcludedIds 为显式排除；
/// 它不声称已经枚举了全部 id。
/// </summary>
public sealed record ViewSelection(
    ViewSelectionMode Mode,
    ViewSelectionScope Scope,
    IReadOnlySet<string> Ids,
    ViewQuery? Query = null,
    IReadOnlySet<string>? ExcludedIds = null)
{
    public static ViewSelection Empty(ViewSelectionMode mode)
        => new(mode, ViewSelectionScope.None, new HashSet<string>(), null, new HashSet<string>());

    public int? Count => Scope == ViewSelectionScope.Query ? null : Ids.Count;
}

/// <summary>同一次查询的不可变快照；表格、分组、统计、树等投影共享此对象。</summary>
public sealed record ViewSnapshot(
    ViewQuery Query,
    ViewPage Page,
    ViewSelection Selection,
    ViewSourceCapabilities Capabilities,
    bool IsStale = false);

public interface IViewProjection<T>
{
    T Project(ViewSnapshot snapshot);
}
