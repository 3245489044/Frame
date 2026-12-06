using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Modules.Frameworks.SurfaceEffectivePlan;

/// <summary>按作用域隔离的原子快照表；回退只选择某一级的完整快照，不跨级拼接字段。</summary>
public sealed class SnapshotRegistry<T>
{
    private readonly ConcurrentDictionary<SurfaceScopeId, AtomicSnapshot<T>> _snapshots = new();

    public SurfaceSnapshot<T> Publish(SurfaceScopeId scope, T value, string? fingerprint = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(value);

        var channel = _snapshots.GetOrAdd(scope, static _ => new AtomicSnapshot<T>());
        return channel.Publish(value, fingerprint);
    }

    public SurfaceSnapshot<T>? ReadExact(SurfaceScopeId scope)
        => scope is not null && _snapshots.TryGetValue(scope, out var channel) ? channel.Current : null;

    /// <summary>按精确视图 → 窗口基线 → 进程基线选择第一个已发布快照。</summary>
    public SurfaceSnapshot<T>? Resolve(SurfaceScopeId scope, out SurfaceScopeId? resolvedScope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        foreach (var candidate in scope.GetFallbackChain())
        {
            var snapshot = ReadExact(candidate);
            if (snapshot is not null)
            {
                resolvedScope = candidate;
                return snapshot;
            }
        }

        resolvedScope = null;
        return null;
    }

    public bool Clear(SurfaceScopeId scope) => _snapshots.TryRemove(scope, out _);

    public IReadOnlyCollection<SurfaceScopeId> Scopes => _snapshots.Keys.ToArray();
}
