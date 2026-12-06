using System;
using System.Collections.Generic;
using System.Linq;
using DataCenter.Protocol.Views;

namespace DataCenter.DataView;

/// <summary>选择状态机：None/Ids/Page/Query；支持单选、多选、跨页保留和查询范围排除。</summary>
internal sealed class ViewSelectionState
{
    private readonly ViewSelectionMode _mode;
    private readonly bool _preserveAcrossPages;
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly HashSet<string> _excluded = new(StringComparer.Ordinal);
    private ViewSelectionScope _scope = ViewSelectionScope.None;
    private ViewQuery? _query;

    public ViewSelectionState(ViewSelectionMode mode, bool preserveAcrossPages)
    {
        _mode = mode;
        _preserveAcrossPages = preserveAcrossPages;
    }

    public ViewSelection Snapshot() => new(
        _mode,
        _scope,
        _ids.ToHashSet(StringComparer.Ordinal),
        _query,
        _excluded.ToHashSet(StringComparer.Ordinal));

    public void Select(string id)
    {
        if (_mode == ViewSelectionMode.None || string.IsNullOrWhiteSpace(id)) return;
        if (_mode == ViewSelectionMode.Single)
        {
            _ids.Clear();
            _ids.Add(id);
            _scope = ViewSelectionScope.Ids;
            return;
        }

        if (_scope == ViewSelectionScope.Query)
        {
            if (!_excluded.Remove(id)) _excluded.Add(id);
            return;
        }

        if (!_ids.Remove(id)) _ids.Add(id);
        _scope = ViewSelectionScope.Ids;
    }

    public void ReplaceIds(IEnumerable<string> ids, ViewSelectionScope scope = ViewSelectionScope.Ids)
    {
        _ids.Clear();
        _excluded.Clear();
        _query = null;
        if (_mode == ViewSelectionMode.Single)
        {
            var first = ids.FirstOrDefault();
            if (first is not null) _ids.Add(first);
        }
        else if (_mode == ViewSelectionMode.Multiple)
        {
            _ids.UnionWith(ids.Where(id => !string.IsNullOrWhiteSpace(id)));
        }
        _scope = _ids.Count == 0 ? ViewSelectionScope.None : scope;
    }

    public void SelectPage(ViewPage page)
    {
        var ids = page.Rows.Select(r => r.Id).ToArray();
        if (!_preserveAcrossPages || _mode == ViewSelectionMode.Single)
        {
            ReplaceIds(ids, ViewSelectionScope.Page);
            return;
        }

        if (_scope == ViewSelectionScope.Query)
        {
            foreach (var id in ids) _excluded.Remove(id);
            return;
        }

        _ids.UnionWith(ids);
        _scope = ViewSelectionScope.Page;
    }

    public void SelectMatchingQuery(ViewQuery query)
    {
        if (_mode != ViewSelectionMode.Multiple) return;
        _ids.Clear();
        _excluded.Clear();
        _query = query;
        _scope = ViewSelectionScope.Query;
    }

    public void Exclude(string id)
    {
        if (_scope == ViewSelectionScope.Query)
        {
            _excluded.Add(id);
        }
        else
        {
            _ids.Remove(id);
            if (_ids.Count == 0) _scope = ViewSelectionScope.None;
        }
    }

    public void Clear()
    {
        _ids.Clear();
        _excluded.Clear();
        _query = null;
        _scope = ViewSelectionScope.None;
    }

    public void OnQueryChanged(ViewQuery query)
    {
        if (_scope == ViewSelectionScope.Query)
        {
            if (!QueryIdentityEquals(_query, query)) Clear();
            else _query = query;
            return;
        }

        if (!_preserveAcrossPages) Clear();
        else _query = null;
    }

    private static bool QueryIdentityEquals(ViewQuery? left, ViewQuery? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;
        return left.DataSet == right.DataSet
            && left.Search == right.Search
            && left.ParentId == right.ParentId
            && FilterSignature(left.Filters) == FilterSignature(right.Filters);
    }

    private static string FilterSignature(IReadOnlyList<ViewFilterNode>? nodes)
    {
        if (nodes is null) return string.Empty;
        return string.Join(";", nodes.Select(Format));
    }

    private static string Format(ViewFilterNode node) => node switch
    {
        ViewFilter f => f.Field + ":" + f.Operator + ":" + Convert.ToString(f.Value)
            + ":" + (f.Values is null ? string.Empty : string.Join(",", f.Values)),
        ViewFilterGroup g => g.Logic + "(" + string.Join("&", g.Children.Select(Format)) + ")",
        _ => node.GetType().Name
    };
}
