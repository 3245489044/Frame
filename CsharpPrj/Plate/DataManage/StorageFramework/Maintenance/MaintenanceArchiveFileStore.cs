using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace UniversalWorkflowFramework.StorageFramework.Maintenance;

/// <summary>内容寻址归档写入结果：相对路径、原始内容摘要与压缩/原始字节数。</summary>
public sealed record MaintenanceArchiveFileResult(
    string RelativePath,
    string ContentDigest,
    long CompressedBytes,
    long OriginalBytes);

/// <summary>归档文件存储失败：Code 为通用机制错误码（not-found / integrity-mismatch / integrity-existing-mismatch）。</summary>
public sealed class MaintenanceArchiveFileException : Exception
{
    public MaintenanceArchiveFileException(string code, string message) : base(message)
        => Code = code;

    public string Code { get; }
}

/// <summary>
/// 通用内容寻址归档文件存储：GZip 压缩 + 原子写入 + 摘要校验；
/// 目录 = &lt;archiveRoot&gt;/&lt;domain&gt;/&lt;digest[0..2]&gt;/&lt;digest&gt;.json.gz；归档不设过期。
/// 不包含任何业务域/表名语义。
/// </summary>
public sealed class MaintenanceArchiveFileStore
{
    private readonly string _root;
    private readonly Func<string, string>? _domainNormalizer;

    public MaintenanceArchiveFileStore(string archiveRoot, Func<string, string>? domainNormalizer = null)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot))
            throw new ArgumentException("archive root is empty", nameof(archiveRoot));
        _root = Path.GetFullPath(archiveRoot);
        _domainNormalizer = domainNormalizer;
    }

    public string Root => _root;

    public static string ResolveRoot(string anchorFilePath, string? configuredRoot)
    {
        if (string.IsNullOrWhiteSpace(anchorFilePath))
            throw new ArgumentException("anchor path is empty", nameof(anchorFilePath));
        var anchorDir = Path.GetDirectoryName(Path.GetFullPath(anchorFilePath)) ?? Directory.GetCurrentDirectory();
        var configured = (configuredRoot ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(Path.Combine(anchorDir, "maintenance", "archive"));
        return Path.IsPathRooted(configured)
            ? Path.GetFullPath(configured)
            : Path.GetFullPath(Path.Combine(anchorDir, configured));
    }

    public static string SanitizeDomain(string? domain)
    {
        var text = (domain ?? string.Empty).Trim();
        if (text.Length == 0) return "unknown";
        var chars = text.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray();
        return new string(chars).ToLowerInvariant();
    }

    public MaintenanceArchiveFileResult Write(string domain, string payload)
    {
        var safeDomain = _domainNormalizer is not null ? _domainNormalizer(domain) : SanitizeDomain(domain);
        var bytes = Encoding.UTF8.GetBytes(payload ?? string.Empty);
        var digest = Sha256Hex(bytes);
        var relative = safeDomain + "/" + digest[..2] + "/" + digest + ".json.gz";
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory!);

        if (File.Exists(path))
        {
            var existingDigest = ReadAndDigest(path);
            if (!string.Equals(existingDigest, digest, StringComparison.Ordinal))
                throw new MaintenanceArchiveFileException("integrity-existing-mismatch", $"归档文件已存在但摘要不匹配：{relative}");
            return new MaintenanceArchiveFileResult(relative, digest, new FileInfo(path).Length, bytes.LongLength);
        }

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = File.Create(temp))
            using (var gzip = new GZipStream(file, CompressionLevel.Optimal, leaveOpen: false))
            {
                gzip.Write(bytes, 0, bytes.Length);
            }
            try
            {
                File.Move(temp, path, overwrite: false);
            }
            catch (IOException) when (File.Exists(path))
            {
                var existingDigest = ReadAndDigest(path);
                if (!string.Equals(existingDigest, digest, StringComparison.Ordinal))
                    throw new MaintenanceArchiveFileException("integrity-existing-mismatch", $"归档文件已存在但摘要不匹配：{relative}");
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { }
            }
        }

        return new MaintenanceArchiveFileResult(relative, digest, new FileInfo(path).Length, bytes.LongLength);
    }

    public string Read(string relativePath, string expectedDigest)
    {
        var archivePath = ResolveInsideRoot(relativePath);
        if (!File.Exists(archivePath))
            throw new MaintenanceArchiveFileException("not-found", $"归档文件不存在：{relativePath}");

        byte[] bytes;
        using (var file = File.OpenRead(archivePath))
        using (var gzip = new GZipStream(file, CompressionMode.Decompress))
        using (var memory = new MemoryStream())
        {
            gzip.CopyTo(memory);
            bytes = memory.ToArray();
        }
        var actual = Sha256Hex(bytes);
        if (!string.Equals(actual, expectedDigest, StringComparison.Ordinal))
            throw new MaintenanceArchiveFileException("integrity-mismatch", $"归档摘要不匹配：expected={expectedDigest} actual={actual}");
        return Encoding.UTF8.GetString(bytes);
    }

    public bool Verify(string relativePath, string expectedDigest)
    {
        try
        {
            Read(relativePath, expectedDigest);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public long DirectorySize()
    {
        try
        {
            if (!Directory.Exists(_root)) return 0;
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }

    public static string Sha256Hex(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private string ResolveInsideRoot(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath)
            || relativePath.Contains("..", StringComparison.Ordinal))
            throw new MaintenanceArchiveFileException("not-found", $"归档文件不存在：{relativePath}");
        var fullRoot = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new MaintenanceArchiveFileException("not-found", $"归档文件不存在：{relativePath}");
        return fullPath;
    }

    private static string ReadAndDigest(string path)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var memory = new MemoryStream();
        gzip.CopyTo(memory);
        return Sha256Hex(memory.ToArray());
    }
}
