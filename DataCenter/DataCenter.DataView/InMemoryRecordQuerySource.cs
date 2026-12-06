using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DataCenter.Protocol.Records;

namespace DataCenter.DataView;

/// <summary>
/// 已聚拢记录集的内存查询源。适用于小数据/现有 Gather 模型；
/// 大表应由数据源实现过滤、排序与分页下推，不能先拉全表。
/// </summary>
public sealed class InMemoryRecordQuerySource : IRecordQuerySource
{
    private readonly IReadOnlyList<RecordSummary> _rows;

    public InMemoryRecordQuerySource(IEnumerable<RecordSummary> rows)
    {
        _rows = rows?.ToArray() ?? throw new ArgumentNullException(nameof(rows));
    }

    public Task<RecordPage> QueryAsync(RecordQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 0 || query.PageSize <= 0)
        {
            return Task.FromResult(RecordPage.Failure(RecordReadStatus.InvalidQuery,
                query.Page, "page-index-and-size-must-be-valid"));
        }

        var rows = _rows.Where(r => r.Id.Domain == query.Domain);
        if (!string.IsNullOrWhiteSpace(query.Filter))
        {
            var term = query.Filter.Trim();
            rows = rows.Where(r =>
                r.Id.Key.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.DisplayKey.Contains(term, StringComparison.OrdinalIgnoreCase)
                || r.Values.Values.Any(v => v?.Contains(term, StringComparison.OrdinalIgnoreCase) == true));
        }

        if (query.FieldFilters is { Count: > 0 })
        {
            foreach (var (field, expected) in query.FieldFilters)
            {
                rows = rows.Where(r => r.Values.TryGetValue(field, out var actual)
                    && string.Equals(actual, expected, StringComparison.Ordinal));
            }
        }

        var materialized = rows.ToArray();
        var total = materialized.Length;
        var pageCount = total == 0 ? 0 : (total + query.PageSize - 1) / query.PageSize;
        var page = pageCount == 0 ? 0 : Math.Min(query.Page, pageCount - 1);

        IEnumerable<RecordSummary> ordered = query.SortKey switch
        {
            null or "key" or "id" => query.Descending
                ? materialized.OrderByDescending(r => r.Id.Key, StringComparer.Ordinal)
                : materialized.OrderBy(r => r.Id.Key, StringComparer.Ordinal),
            "display" or "displayKey" => query.Descending
                ? materialized.OrderByDescending(r => r.DisplayKey, StringComparer.Ordinal)
                : materialized.OrderBy(r => r.DisplayKey, StringComparer.Ordinal),
            _ => SortByField(materialized, query.SortKey, query.Descending)
        };

        var pageRows = ordered.Skip(page * query.PageSize).Take(query.PageSize).ToArray();
        var groups = query.IncludeGroups
            ? pageRows.GroupBy(r => r.Group ?? string.Empty)
                .Select(g => new RecordGroup(g.Key, g.ToArray(), g.Count())).ToArray()
            : new[] { new RecordGroup(string.Empty, pageRows, total) };

        var status = total == 0 ? RecordReadStatus.Empty : RecordReadStatus.Ok;
        var diagnostic = total == 0 ? "no-match" : null;
        return Task.FromResult(new RecordPage(status, groups, total, page, pageCount,
            null, null, null, diagnostic));
    }

    private static IEnumerable<RecordSummary> SortByField(
        IEnumerable<RecordSummary> rows, string field, bool descending)
        => descending
            ? rows.OrderByDescending(r => r.Values.TryGetValue(field, out var v) ? v : null,
                StringComparer.Ordinal)
            : rows.OrderBy(r => r.Values.TryGetValue(field, out var v) ? v : null,
                StringComparer.Ordinal);
}
