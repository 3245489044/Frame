using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DataCenter.Protocol.Views;

namespace DataCenter.DataView;

/// <summary>
/// 小数据/已物化集合的完整内存查询引擎。过滤、排序、分组、聚合均先作用于完整结果，再分页。
/// 大数据源应实现 IViewSource 下推；本类不负责假装数据库分页。
/// </summary>
public sealed class InMemoryViewSource : IViewSource
{
    private readonly IReadOnlyList<ViewRow> _rows;

    public InMemoryViewSource(IEnumerable<ViewRow> rows)
    {
        _rows = rows?.ToArray() ?? throw new ArgumentNullException(nameof(rows));
        Capabilities = ViewSourceCapabilities.Full with { Cursor = false };
    }

    public ViewSourceCapabilities Capabilities { get; }

    public Task<ViewPage> QueryAsync(ViewQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 0 || query.PageSize <= 0)
            return Task.FromResult(ViewPage.Failure(ViewReadStatus.InvalidQuery,
                query.Page, "invalid-page"));

        var rows = _rows.Where(r => r.DataSet == query.DataSet);
        if (!string.IsNullOrWhiteSpace(query.ParentId))
            rows = rows.Where(r => r.ParentId == query.ParentId);
        if (!string.IsNullOrWhiteSpace(query.Search))
            rows = rows.Where(r => SearchMatches(r, query.Search.Trim()));
        if (query.Filters is { Count: > 0 })
            rows = rows.Where(r => query.Filters.All(f => FilterMatches(r, f)));

        var filtered = rows.ToArray();
        var total = filtered.Length;
        var pageCount = total == 0 ? 0 : (total + query.PageSize - 1) / query.PageSize;
        var page = pageCount == 0 ? 0 : Math.Min(query.Page, pageCount - 1);

        var ordered = ApplySorts(filtered, query.Sorts);
        var pageRows = ordered.Skip(page * query.PageSize).Take(query.PageSize).ToArray();
        var groups = BuildGroups(filtered, pageRows, query.GroupBy);
        var aggregates = ComputeAggregates(filtered, query.Aggregates);
        var status = total == 0 ? ViewReadStatus.Empty : ViewReadStatus.Ok;
        var diagnostic = total == 0 ? "no-match" : null;

        return Task.FromResult(new ViewPage(status, pageRows, groups, aggregates,
            query.IncludeTotalCount ? total : null, page, pageCount,
            null, null, null, diagnostic));
    }

    private static IEnumerable<ViewRow> ApplySorts(
        IEnumerable<ViewRow> rows,
        IReadOnlyList<ViewSort>? sorts)
    {
        if (sorts is not { Count: > 0 })
            return rows.OrderBy(r => r.Id, StringComparer.Ordinal);

        IOrderedEnumerable<ViewRow>? ordered = null;
        var comparer = Comparer<object?>.Create(Compare);
        foreach (var sort in sorts)
        {
            var field = sort.Field;
            ordered = ordered is null
                ? sort.Descending
                    ? rows.OrderByDescending(r => Value(r, field), comparer)
                    : rows.OrderBy(r => Value(r, field), comparer)
                : sort.Descending
                    ? ordered.ThenByDescending(r => Value(r, field), comparer)
                    : ordered.ThenBy(r => Value(r, field), comparer);
        }
        return ordered!;
    }

    private static IReadOnlyList<ViewGroup> BuildGroups(
        ViewRow[] filtered,
        ViewRow[] pageRows,
        IReadOnlyList<string>? groupFields)
    {
        if (groupFields is not { Count: > 0 })
        {
            return new[]
            {
                new ViewGroup(string.Empty, pageRows, filtered.Length)
            };
        }

        return filtered
            .GroupBy(r => GroupKey(r, groupFields))
            .Select(g => new ViewGroup(g.Key,
                pageRows.Where(r => GroupKey(r, groupFields) == g.Key).ToArray(),
                g.Count()))
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToArray();
    }

    private static Dictionary<string, object?> ComputeAggregates(
        ViewRow[] rows,
        IReadOnlyList<ViewAggregate>? aggregates)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (aggregates is null) return result;

        foreach (var aggregate in aggregates)
        {
            var values = aggregate.Field is null
                ? Array.Empty<object?>()
                : rows.Select(r => Value(r, aggregate.Field)).ToArray();
            result[aggregate.Alias] = aggregate.Operation switch
            {
                "count" => (double)rows.Length,
                "sum" => ToDoubles(values).Sum(),
                "avg" => ToDoubles(values).Any() ? ToDoubles(values).Average() : null,
                "min" => ToDoubles(values).Any() ? ToDoubles(values).Min() : null,
                "max" => ToDoubles(values).Any() ? ToDoubles(values).Max() : null,
                _ => throw new NotSupportedException("aggregate:" + aggregate.Operation)
            };
        }
        return result;
    }

    private static IEnumerable<double> ToDoubles(IEnumerable<object?> values)
        => values.Select(TryDouble).Where(v => v.HasValue).Select(v => v!.Value);

    private static double? TryDouble(object? value)
    {
        if (value is null) return null;
        if (value is double d) return d;
        if (value is float f) return f;
        if (value is decimal m) return (double)m;
        if (value is IConvertible)
        {
            try { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
            {
                return null;
            }
        }
        return null;
    }

    private static string GroupKey(ViewRow row, IReadOnlyList<string> fields)
        => string.Join("|", fields.Select(f => Convert.ToString(Value(row, f), CultureInfo.InvariantCulture)));

    private static bool SearchMatches(ViewRow row, string term)
        => row.Id.Contains(term, StringComparison.OrdinalIgnoreCase)
            || (row.Payload?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
            || row.Values.Values.Any(v => Convert.ToString(v, CultureInfo.InvariantCulture)
                ?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);

    private static object? Value(ViewRow row, string field) => field switch
    {
        ViewField.Id => row.Id,
        ViewField.DataSet => row.DataSet,
        ViewField.Kind => row.Kind,
        ViewField.ParentId => row.ParentId,
        ViewField.Revision => row.Revision,
        _ => row.Values.TryGetValue(field, out var value) ? value : null
    };

    private static bool FilterMatches(ViewRow row, ViewFilterNode node) => node switch
    {
        ViewFilter leaf => LeafMatches(row, leaf),
        ViewFilterGroup group => group.Logic == ViewFilterLogic.All
            ? group.Children.All(child => FilterMatches(row, child))
            : group.Children.Any(child => FilterMatches(row, child)),
        _ => false
    };

    private static bool LeafMatches(ViewRow row, ViewFilter filter)
    {
        var actual = Value(row, filter.Field);
        switch (filter.Operator)
        {
            case ViewFilterOperator.IsNull: return actual is null;
            case ViewFilterOperator.NotNull: return actual is not null;
            case ViewFilterOperator.In:
                return filter.Values?.Any(expected => Compare(actual, expected) == 0) == true;
        }

        var expected = filter.Value;
        var comparison = Compare(actual, expected);
        var text = Convert.ToString(actual, CultureInfo.InvariantCulture) ?? string.Empty;
        var term = Convert.ToString(expected, CultureInfo.InvariantCulture) ?? string.Empty;
        return filter.Operator switch
        {
            ViewFilterOperator.Eq => comparison == 0,
            ViewFilterOperator.Ne => comparison != 0,
            ViewFilterOperator.Gt => comparison > 0,
            ViewFilterOperator.Gte => comparison >= 0,
            ViewFilterOperator.Lt => comparison < 0,
            ViewFilterOperator.Lte => comparison <= 0,
            ViewFilterOperator.Contains => text.Contains(term, StringComparison.OrdinalIgnoreCase),
            ViewFilterOperator.StartsWith => text.StartsWith(term, StringComparison.OrdinalIgnoreCase),
            ViewFilterOperator.EndsWith => text.EndsWith(term, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static int Compare(object? actual, object? expected)
    {
        if (actual is null && expected is null) return 0;
        if (actual is null) return -1;
        if (expected is null) return 1;

        var a = TryDouble(actual);
        var b = TryDouble(expected);
        if (a.HasValue && b.HasValue) return a.Value.CompareTo(b.Value);
        if (actual is IComparable comparable && actual.GetType().IsInstanceOfType(expected))
            return comparable.CompareTo(expected);
        return string.Compare(
            Convert.ToString(actual, CultureInfo.InvariantCulture),
            Convert.ToString(expected, CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }
}
