#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.Tasks;

public interface ITaskStore
{
    ValueTask SaveAsync(TaskRecord record, CancellationToken cancellationToken = default);

    ValueTask<TaskRecord?> GetAsync(string taskId, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<TaskRecord>> ListAsync(TaskQuery query, CancellationToken cancellationToken = default);

    ValueTask<TaskRecord?> FindByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default);
}

public sealed class InMemoryTaskStore : ITaskStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, TaskRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _idempotency = new(StringComparer.OrdinalIgnoreCase);

    public ValueTask SaveAsync(TaskRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _records[record.TaskId] = record;
            if (!string.IsNullOrWhiteSpace(record.IdempotencyKey))
                _idempotency[record.IdempotencyKey!] = record.TaskId;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<TaskRecord?> GetAsync(string taskId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _records.TryGetValue(taskId, out var record);
            return ValueTask.FromResult(record);
        }
    }

    public ValueTask<IReadOnlyList<TaskRecord>> ListAsync(TaskQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        query ??= new TaskQuery();
        lock (_gate)
        {
            IEnumerable<TaskRecord> items = _records.Values;
            if (!string.IsNullOrWhiteSpace(query.Kind))
                items = items.Where(r => string.Equals(r.Kind, query.Kind, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(query.Action))
                items = items.Where(r => string.Equals(r.Action, query.Action, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(query.State))
                items = items.Where(r => string.Equals(r.State, query.State, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(query.BatchId))
                items = items.Where(r => string.Equals(r.BatchId, query.BatchId, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(query.IdempotencyKey))
                items = items.Where(r => string.Equals(r.IdempotencyKey, query.IdempotencyKey, StringComparison.OrdinalIgnoreCase));

            var limit = query.Limit <= 0 ? 20 : Math.Min(query.Limit, 500);
            var offset = Math.Max(0, query.Offset);
            return ValueTask.FromResult<IReadOnlyList<TaskRecord>>(items
                .OrderByDescending(r => r.CreatedAtUtc)
                .ThenByDescending(r => r.TaskId, StringComparer.Ordinal)
                .Skip(offset)
                .Take(limit)
                .ToArray());
        }
    }

    public ValueTask<TaskRecord?> FindByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return ValueTask.FromResult<TaskRecord?>(null);
        lock (_gate)
        {
            return ValueTask.FromResult(_idempotency.TryGetValue(idempotencyKey, out var taskId)
                && _records.TryGetValue(taskId, out var record)
                ? record
                : null);
        }
    }
}
