using System.Security.Cryptography;
using System.Text;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>内容摘要（默认 SHA-256，十六进制小写）；对象是原始 payload，不含包装元数据。</summary>
public readonly record struct ContentDigest
{
    private ContentDigest(string hex)
    {
        Hex = hex;
    }

    public string Hex { get; }

    public string Algorithm => "sha256";

    public static ContentDigest Compute(ReadOnlySpan<byte> payload)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(payload, hash);
        return new ContentDigest(Convert.ToHexString(hash).ToLowerInvariant());
    }

    public static ContentDigest ComputeUtf8(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Compute(Encoding.UTF8.GetBytes(text));
    }

    public static ContentDigest Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("content-digest-empty", nameof(value));
        var text = value.Trim();
        if (text.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) text = text["sha256:".Length..];
        if (text.Length != 64 || text.Any(c => !Uri.IsHexDigit(c)))
        {
            throw new ArgumentException("content-digest-invalid:" + value, nameof(value));
        }

        return new ContentDigest(text.ToLowerInvariant());
    }

    public override string ToString() => Algorithm + ":" + Hex;
}

/// <summary>Blob 引用（节点/任务/slice 只存引用与摘要，不重复存全文）。</summary>
public sealed record BlobRef
{
    public BlobRef(ContentDigest digest, long bytes, string codec = "identity")
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        if (string.IsNullOrWhiteSpace(codec)) throw new ArgumentException("blob-codec-empty", nameof(codec));
        Digest = digest;
        Bytes = bytes;
        Codec = codec.Trim();
    }

    public ContentDigest Digest { get; }

    public long Bytes { get; }

    public string Codec { get; }
}

/// <summary>某所有者（表/键/角色）对 Blob 的引用；用于引用计数与去重审计。</summary>
public sealed record BlobReference(string OwnerTable, string OwnerKey, ContentDigest Digest, string Role)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(OwnerTable)) throw new ArgumentException("blob-ref-owner-table-empty");
        if (string.IsNullOrWhiteSpace(OwnerKey)) throw new ArgumentException("blob-ref-owner-key-empty");
        if (string.IsNullOrWhiteSpace(Role)) throw new ArgumentException("blob-ref-role-empty");
        if (string.IsNullOrEmpty(Digest.Hex)) throw new ArgumentException("blob-ref-digest-empty");
    }

    public string Identity => OwnerTable + "\u001f" + OwnerKey + "\u001f" + Role;
}

/// <summary>写入结果：Deduplicated=true 表示命中已有 payload，未新增存储。</summary>
public sealed record BlobPutResult(BlobRef Ref, bool Deduplicated);

public sealed record BlobPayload(BlobRef Ref, byte[] Bytes);

/// <summary>Blob 存储统计：用于验证“去重/引用化”效果。</summary>
public sealed record BlobStoreStats(
    int UniqueBlobs,
    long StoredBytes,
    long LogicalBytes,
    long PutCount,
    long DeduplicatedPutCount,
    int ReferenceCount)
{
    public double DeduplicationRatio => LogicalBytes <= 0 ? 0 : 1d - (double)StoredBytes / LogicalBytes;
}

/// <summary>内容寻址 Blob 存储端口；真实实现可用 SQLite/文件，测试用内存实现。</summary>
public interface IBlobStore
{
    BlobPutResult Put(ReadOnlySpan<byte> payload, string codec = "identity");

    bool TryGet(ContentDigest digest, out BlobPayload? payload);

    bool Contains(ContentDigest digest);

    void AddReference(BlobReference reference);

    bool RemoveReference(BlobReference reference);

    int ReferenceCount(ContentDigest digest);

    BlobStoreStats Stats();
}

/// <summary>
/// 内存内容寻址存储：按原始 payload 的 SHA-256 去重，并维护所有者引用。
/// <para>线程安全；不执行磁盘/数据库 IO，供纯内核测试与宿主适配前的语义基准。</para>
/// </summary>
public sealed class InMemoryBlobStore : IBlobStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BlobReference> _references = new(StringComparer.Ordinal);
    private long _logicalBytes;
    private long _putCount;
    private long _deduplicatedPutCount;

    public BlobPutResult Put(ReadOnlySpan<byte> payload, string codec = "identity")
    {
        if (string.IsNullOrWhiteSpace(codec)) throw new ArgumentException("blob-codec-empty", nameof(codec));
        var digest = ContentDigest.Compute(payload);
        var key = digest.Hex;
        lock (_gate)
        {
            _putCount++;
            _logicalBytes += payload.Length;
            if (_entries.TryGetValue(key, out var existing))
            {
                _deduplicatedPutCount++;
                return new BlobPutResult(existing.Ref, Deduplicated: true);
            }

            var refValue = new BlobRef(digest, payload.Length, codec.Trim());
            _entries[key] = new Entry(refValue, payload.ToArray());
            return new BlobPutResult(refValue, Deduplicated: false);
        }
    }

    public bool TryGet(ContentDigest digest, out BlobPayload? payload)
    {
        if (string.IsNullOrEmpty(digest.Hex))
        {
            payload = null;
            return false;
        }

        lock (_gate)
        {
            if (!_entries.TryGetValue(digest.Hex, out var existing))
            {
                payload = null;
                return false;
            }

            payload = new BlobPayload(existing.Ref, existing.Bytes.ToArray());
            return true;
        }
    }

    public bool Contains(ContentDigest digest)
    {
        if (string.IsNullOrEmpty(digest.Hex)) return false;
        lock (_gate) return _entries.ContainsKey(digest.Hex);
    }

    public void AddReference(BlobReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        reference.Validate();
        lock (_gate)
        {
            if (!_entries.ContainsKey(reference.Digest.Hex))
            {
                throw new InvalidOperationException("blob-ref-missing:" + reference.Digest);
            }

            _references[reference.Identity] = reference;
        }
    }

    public bool RemoveReference(BlobReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        reference.Validate();
        lock (_gate) return _references.Remove(reference.Identity);
    }

    public int ReferenceCount(ContentDigest digest)
    {
        if (string.IsNullOrEmpty(digest.Hex)) return 0;
        lock (_gate)
        {
            var count = 0;
            foreach (var reference in _references.Values)
            {
                if (reference.Digest == digest) count++;
            }

            return count;
        }
    }

    public BlobStoreStats Stats()
    {
        lock (_gate)
        {
            long stored = 0;
            foreach (var entry in _entries.Values) stored += entry.Ref.Bytes;
            return new BlobStoreStats(
                _entries.Count,
                stored,
                _logicalBytes,
                _putCount,
                _deduplicatedPutCount,
                _references.Count);
        }
    }

    private sealed record Entry(BlobRef Ref, byte[] Bytes);
}
