#nullable enable

using System;
using System.Threading;

namespace Modules.Frameworks.Ownership;

/// <summary>资源使用方式。</summary>
public enum ResourceUse
{
    /// <summary>只读（可并发）。</summary>
    Read,

    /// <summary>只写（独占）。</summary>
    Write,

    /// <summary>读写（独占，语义等同 <see cref="Write"/>）。</summary>
    ReadWrite,
}

/// <summary>资源标识（命名空间 + 标识）。</summary>
public readonly record struct ResourceId
{
    /// <summary>构造资源标识；任一为空 ⇒ 抛。</summary>
    /// <param name="resourceNamespace">资源命名空间。</param>
    /// <param name="id">资源标识。</param>
    public ResourceId(string resourceNamespace, string id)
    {
        if (string.IsNullOrWhiteSpace(resourceNamespace))
        {
            throw new ArgumentException("资源命名空间不能为空", nameof(resourceNamespace));
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("资源标识不能为空", nameof(id));
        }

        Namespace = resourceNamespace;
        Id = id;
    }

    /// <summary>资源命名空间。</summary>
    public string Namespace { get; }

    /// <summary>资源标识。</summary>
    public string Id { get; }

    /// <inheritdoc />
    public override string ToString() => Namespace + ":" + Id;
}

/// <summary>资源租约（写/读权凭证；<c>Dispose</c> 释放）。</summary>
public sealed class ResourceLease : IDisposable
{
    private readonly ResourceOwnership _owner;
    private int _disposed;

    internal ResourceLease(ResourceOwnership owner, ResourceId id, ResourceUse use, string holder, bool nested)
    {
        _owner = owner;
        Id = id;
        Use = use;
        Holder = holder;
        IsNested = nested;
    }

    /// <summary>资源标识。</summary>
    public ResourceId Id { get; }

    /// <summary>使用方式。</summary>
    public ResourceUse Use { get; }

    /// <summary>持有者标识（日志/冲突证据）。</summary>
    public string Holder { get; }

    /// <summary>是否为同持有者重入（重入释放只减深度，不释放写权）。</summary>
    public bool IsNested { get; }

    /// <summary>是否已释放。</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>释放租约；幂等。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _owner.Release(this);
    }
}

/// <summary>资源所有权（写者仲裁）。</summary>
public interface IResourceOwnership
{
    /// <summary>取租约；冲突 ⇒ 抛（fail-fast）。</summary>
    /// <param name="id">资源标识。</param>
    /// <param name="use">使用方式。</param>
    /// <param name="holder">持有者标识。</param>
    ResourceLease Acquire(ResourceId id, ResourceUse use, string holder);

    /// <summary>尝试取写租约；已有其它写者/读者 ⇒ false（不抛）。</summary>
    /// <param name="id">资源标识。</param>
    /// <param name="holder">持有者标识。</param>
    /// <param name="lease">成功时的租约。</param>
    bool TryClaimWriter(ResourceId id, string holder, out ResourceLease? lease);

    /// <summary>资源当前是否有写者（诊断用）。</summary>
    /// <param name="id">资源标识。</param>
    bool IsHeld(ResourceId id);
}
