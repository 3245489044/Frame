#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.Tasks;

public sealed class TaskKindRegistry
{
    private readonly Dictionary<string, TaskKindDescriptor> _kinds = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<TaskKindDescriptor> All => _kinds.Values.ToArray();

    public TaskKindRegistry Register(TaskKindDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        descriptor.Validate();
        if (!_kinds.TryAdd(descriptor.Kind, descriptor))
            throw new InvalidOperationException("task-kind-duplicate:" + descriptor.Kind);
        return this;
    }

    public TaskKindRegistry RegisterRange(IEnumerable<TaskKindDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        foreach (var descriptor in descriptors) Register(descriptor);
        return this;
    }

    public bool TryGet(string? kind, out TaskKindDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            descriptor = null!;
            return false;
        }
        return _kinds.TryGetValue(kind!.Trim(), out descriptor!);
    }

    public TaskKindDescriptor GetRequired(string? kind)
    {
        if (!TryGet(kind, out var descriptor))
            throw new KeyNotFoundException("task-kind-unknown:" + (kind ?? string.Empty));
        return descriptor;
    }

    public bool Contains(string? kind) => !string.IsNullOrWhiteSpace(kind) && _kinds.ContainsKey(kind!.Trim());
}
