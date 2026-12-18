using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Modules.Frameworks.DeclarativeWorkflow;

/// <summary>编译产物缓存：按 key + 内容指纹缓存不可变 Catalog；指纹变化即重新投影。</summary>
public sealed class WorkflowCatalogRegistry
{
    private sealed record Entry(string Fingerprint, WorkflowCatalogSpec Catalog);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public WorkflowCatalogSpec GetOrCompile(string key, string fingerprint, Func<WorkflowCatalogSpec> compile)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("缓存 key 不能为空", nameof(key));
        ArgumentNullException.ThrowIfNull(compile);
        fingerprint ??= string.Empty;

        if (_entries.TryGetValue(key, out var existing) &&
            string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return existing.Catalog;
        }

        var compiled = compile() ?? throw new InvalidOperationException($"工作流目录编译返回 null：{key}");
        _entries[key] = new Entry(fingerprint, compiled);
        return compiled;
    }

    public void Invalidate(string key)
    {
        if (!string.IsNullOrWhiteSpace(key)) _entries.TryRemove(key, out _);
    }

    public void Clear() => _entries.Clear();

    public IReadOnlyCollection<string> Keys => new List<string>(_entries.Keys);
}
