using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace UniversalWorkflowFramework.DataManage;

/// <summary>一个存档段：键不透明，载荷由上层编解码。</summary>
public readonly record struct SectionRecord(long Key, byte[] Payload);

/// <summary>存档头：格式版本与结构版本分离——格式管二进制布局，结构版本管内容 schema（如方块的 catalogVersion）。</summary>
public readonly record struct SectionSaveHeader(
    int FormatVersion,
    int SchemaVersion,
    string Tag,
    long CreatedUtcTicks,
    int SectionCount)
{
    public static SectionSaveHeader Create(int formatVersion, int schemaVersion, string tag, int sectionCount)
        => new(formatVersion, schemaVersion, tag, DateTime.UtcNow.Ticks, sectionCount);
}

/// <summary>段级迁移：只在格式版本落后时按 FromVersion→ToVersion 顺序应用。</summary>
public interface ISectionMigration
{
    int FromVersion { get; }
    int ToVersion { get; }
    byte[] Migrate(long key, byte[] payload);
}

/// <summary>存档读取结果。</summary>
public sealed class SectionSaveFile
{
    public SectionSaveHeader Header { get; }
    public IReadOnlyDictionary<long, byte[]> Sections { get; }
    public string SourcePath { get; }
    public bool UsedBackup { get; }

    internal SectionSaveFile(SectionSaveHeader header, IReadOnlyDictionary<long, byte[]> sections, string sourcePath, bool usedBackup)
    {
        Header = header;
        Sections = sections;
        SourcePath = sourcePath;
        UsedBackup = usedBackup;
    }

    public byte[]? GetSection(long key) => Sections.TryGetValue(key, out var payload) ? payload : null;
}

/// <summary>一次落盘屏障实际覆盖的字节面（文件数 + 字节数）：耐久口径是结果的一部分，必须显式可入账。</summary>
public readonly record struct DurabilityBarrier(int Files, long Bytes);

/// <summary>
/// 「写 → 落盘 → 可见」的唯一实现：暂存（只写 <c>.tmp</c>，目标不动、不落盘）→ 屏障（对本次写入的每一个
/// <c>.tmp</c> 做一次 fsync）→ 发布（原子替换目标）。
/// <para>屏障覆盖<b>本次写集里的全部字节</b>，而不是只覆盖「最后一个文件」；因此「整档已落盘」这一声明
/// 与「哪些字节真的过了 fsync」是同一个事实（<see cref="Flush"/> 返回 <see cref="DurabilityBarrier"/>）。</para>
/// <para>提交一律走 <see cref="File.Replace"/>（旧档移到 <c>.bak</c>）或 <c>File.Move(overwrite)</c>
/// ⇒ MoveFileEx(REPLACE_EXISTING)，不做 delete + move。</para>
/// <para>边界（不夸大）：只保证文件内容落盘；目录项本身在 Windows 上无法 fsync，替换的元数据原子性由 MoveFileEx 提供。</para>
/// </summary>
public sealed class AtomicFileSet
{
    private readonly List<(string Path, long Bytes)> _staged = new();
    private int _flushed;

    /// <summary>暂存路径（与目标同目录，保证替换不跨卷）。</summary>
    public static string StagedPathFor(string path) => path + ".tmp";

    /// <summary>本次写集已暂存的文件数（含已过屏障的）。</summary>
    public int StagedFiles => _staged.Count;

    /// <summary>只写 <c>.tmp</c>：不改目标、不落盘。</summary>
    public void Stage(string path, ReadOnlySpan<byte> bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using (var stream = new FileStream(
                   StagedPathFor(path), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
        }

        _staged.Add((path, bytes.Length));
    }

    /// <summary>只写 <c>.tmp</c>（流式写入大载荷，避免先把整份内容拼成数组）。</summary>
    public void Stage(string path, Action<Stream> write)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(write);

        long bytes;
        using (var stream = new FileStream(
                   StagedPathFor(path), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            write(stream);
            bytes = stream.Length;
        }

        _staged.Add((path, bytes));
    }

    /// <summary>对本次尚未过屏障的每一个暂存文件做 fsync；返回屏障覆盖的文件数与字节数。</summary>
    public DurabilityBarrier Flush()
    {
        int files = 0;
        long bytes = 0;
        for (; _flushed < _staged.Count; _flushed++)
        {
            var (path, length) = _staged[_flushed];
            using var stream = new FileStream(
                StagedPathFor(path), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            stream.Flush(flushToDisk: true);
            files++;
            bytes += length;
        }

        return new DurabilityBarrier(files, bytes);
    }

    /// <summary>把已暂存文件原子替换到目标；<paramref name="keepBackup"/> 时旧档作为 <c>.bak</c> 保留。</summary>
    public void Publish(string path, bool keepBackup)
    {
        string staged = StagedPathFor(path);
        if (keepBackup && File.Exists(path))
        {
            try
            {
                File.Replace(staged, path, path + ".bak", ignoreMetadataErrors: true);
                return;
            }
            catch
            {
                // File.Replace 在部分文件系统/已存在 .bak 的边界上会失败，退化为覆盖移动。
            }
        }

        File.Move(staged, path, overwrite: true);
    }

    /// <summary>单文件「写 → 落盘 → 可见」（屏障只覆盖这一个文件）。</summary>
    public static void WriteFile(string path, ReadOnlySpan<byte> bytes, bool keepBackup)
    {
        var set = new AtomicFileSet();
        set.Stage(path, bytes);
        set.Flush();
        set.Publish(path, keepBackup);
    }
}

/// <summary>存档结构/校验失败：带路径与具体原因，避免把损坏存档静默当成空世界。</summary>
public sealed class SectionStoreException : Exception
{
    public string Path { get; }
    public string Reason { get; }

    public SectionStoreException(string path, string reason, Exception? inner = null)
        : base($"存档 {path} 无效：{reason}", inner)
    {
        Path = path;
        Reason = reason;
    }
}

/// <summary>
/// 版本化分区存档：头版本 + 段级迁移 + SHA-256 校验 + 原子写（temp → replace，保留 .bak）。
/// <para>与体素/游戏语义无关：键和段载荷完全由调用方解释。</para>
/// <para>写路径不自己实现耐久：走 <see cref="AtomicFileSet"/>（与整档/增量写共用的唯一「写 → 落盘 → 可见」协议）。
/// 本类的写集就是这一个数据文件，因此「写完是否耐久」的答案是「返回前该文件内容已过屏障」——
/// 与整档写（整份写集过屏障）是同一套协议、不同写集，不是两套实现。</para>
/// </summary>
public sealed class SectionedSaveStore
{
    private const int Magic = 0x53565331; // "SVS1"
    private const int HeaderBytes = 4 + 4 + 4 + 8 + 4 + 4 + 32;

    private readonly int _formatVersion;

    public SectionedSaveStore(int formatVersion = 1)
    {
        if (formatVersion <= 0) throw new ArgumentOutOfRangeException(nameof(formatVersion));
        _formatVersion = formatVersion;
    }

    public int FormatVersion => _formatVersion;

    public void Save(string path, SectionSaveHeader header, IEnumerable<SectionRecord> sections)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(sections);

        var records = new List<SectionRecord>();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var keyBytes = new byte[sizeof(long)];

        foreach (var record in sections)
        {
            if (record.Payload is null)
                throw new SectionStoreException(path, $"段 {record.Key} 载荷为 null");

            records.Add(record);
            BitConverter.TryWriteBytes(keyBytes, record.Key);
            hash.AppendData(keyBytes);
            hash.AppendData(BitConverter.GetBytes(record.Payload.Length));
            hash.AppendData(record.Payload);
        }

        byte[] checksum = hash.GetHashAndReset();
        var finalHeader = header with
        {
            FormatVersion = _formatVersion,
            SectionCount = records.Count,
            CreatedUtcTicks = header.CreatedUtcTicks == 0 ? DateTime.UtcNow.Ticks : header.CreatedUtcTicks
        };

        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var staged = new AtomicFileSet();
        try
        {
            staged.Stage(path, stream =>
            {
                using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
                WriteHeader(writer, finalHeader, checksum);
                foreach (var record in records)
                {
                    writer.Write(record.Key);
                    writer.Write(record.Payload.Length);
                    writer.Write(record.Payload);
                }
                writer.Flush();
            });

            // 「写完是否耐久」只有一个答案：本次写集全部过屏障之后，目标才允许可见。
            staged.Flush();
            staged.Publish(path, keepBackup: true);
        }
        catch (Exception ex) when (ex is not SectionStoreException)
        {
            TryDelete(AtomicFileSet.StagedPathFor(path));
            throw new SectionStoreException(path, $"写入失败：{ex.Message}", ex);
        }
    }

    public SectionSaveFile Load(string path, int? expectedFormatVersion = null, IEnumerable<ISectionMigration>? migrations = null)
    {
        var (file, _) = LoadCore(path, expectedFormatVersion ?? _formatVersion, migrations);
        return file;
    }

    /// <summary>主存档损坏时回退 .bak；两者都失败才抛出（带主/备两条原因）。</summary>
    public SectionSaveFile LoadWithRecovery(string path, int? expectedFormatVersion = null, IEnumerable<ISectionMigration>? migrations = null)
    {
        string backup = path + ".bak";
        SectionStoreException? primaryError = null;

        if (File.Exists(path))
        {
            try
            {
                var (file, _) = LoadCore(path, expectedFormatVersion ?? _formatVersion, migrations);
                return new SectionSaveFile(file.Header, file.Sections, path, usedBackup: false);
            }
            catch (SectionStoreException ex)
            {
                primaryError = ex;
            }
        }

        if (File.Exists(backup))
        {
            var (file, _) = LoadCore(backup, expectedFormatVersion ?? _formatVersion, migrations);
            return new SectionSaveFile(file.Header, file.Sections, backup, usedBackup: true);
        }

        throw primaryError ?? new SectionStoreException(path, "文件不存在且无可用备份");
    }

    private (SectionSaveFile File, int RawFormatVersion) LoadCore(
        string path, int expectedFormatVersion, IEnumerable<ISectionMigration>? migrations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new SectionStoreException(path, "文件不存在");

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            throw new SectionStoreException(path, $"读取失败：{ex.Message}", ex);
        }

        if (bytes.Length < HeaderBytes)
            throw new SectionStoreException(path, $"文件截断：仅 {bytes.Length} 字节，头部至少 {HeaderBytes} 字节");

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);

            int magic = reader.ReadInt32();
            if (magic != Magic)
                throw new SectionStoreException(path, "魔数不匹配（不是本格式存档）");

            int formatVersion = reader.ReadInt32();
            int schemaVersion = reader.ReadInt32();
            long createdTicks = reader.ReadInt64();
            int sectionCount = reader.ReadInt32();
            int tagLength = reader.ReadInt32();
            if (sectionCount < 0 || sectionCount > 1_000_000)
                throw new SectionStoreException(path, $"段数非法：{sectionCount}");
            if (tagLength < 0 || tagLength > 4096)
                throw new SectionStoreException(path, $"标签长度非法：{tagLength}");

            byte[] expectedChecksum = reader.ReadBytes(32);
            if (expectedChecksum.Length != 32)
                throw new SectionStoreException(path, "校验和字段截断");

            string tag = tagLength == 0 ? "" : Encoding.UTF8.GetString(reader.ReadBytes(tagLength));
            if (stream.Position > bytes.Length)
                throw new SectionStoreException(path, "头部截断");

            var sections = new Dictionary<long, byte[]>(sectionCount);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var keyBytes = new byte[sizeof(long)];
            for (int i = 0; i < sectionCount; i++)
            {
                if (stream.Position + sizeof(long) + sizeof(int) > bytes.Length)
                    throw new SectionStoreException(path, $"第 {i} 段头部截断");

                long key = reader.ReadInt64();
                int length = reader.ReadInt32();
                if (length < 0 || length > bytes.Length)
                    throw new SectionStoreException(path, $"第 {i} 段长度非法：{length}");
                if (stream.Position + length > bytes.Length)
                    throw new SectionStoreException(path, $"第 {i} 段截断：需要 {length} 字节，剩余 {bytes.Length - stream.Position}");

                byte[] payload = reader.ReadBytes(length);
                sections[key] = payload;

                BitConverter.TryWriteBytes(keyBytes, key);
                hash.AppendData(keyBytes);
                hash.AppendData(BitConverter.GetBytes(length));
                hash.AppendData(payload);
            }

            byte[] actualChecksum = hash.GetHashAndReset();
            if (!CryptographicOperations.FixedTimeEquals(expectedChecksum, actualChecksum))
                throw new SectionStoreException(path, "校验和不匹配（内容损坏或被截断）");

            if (formatVersion > expectedFormatVersion)
                throw new SectionStoreException(
                    path, $"存档格式版本 {formatVersion} 高于当前支持 {expectedFormatVersion}（拒绝静默降级）");

            if (formatVersion < expectedFormatVersion)
            {
                var ordered = new List<ISectionMigration>();
                if (migrations != null) ordered.AddRange(migrations);
                ordered.Sort((a, b) => a.FromVersion.CompareTo(b.FromVersion));

                int current = formatVersion;
                foreach (var migration in ordered)
                {
                    if (migration.FromVersion != current) continue;
                    foreach (var key in new List<long>(sections.Keys))
                        sections[key] = migration.Migrate(key, sections[key]);
                    current = migration.ToVersion;
                }

                if (current != expectedFormatVersion)
                    throw new SectionStoreException(
                        path, $"缺少 {current}→{expectedFormatVersion} 的段迁移");
            }

            var header = new SectionSaveHeader(formatVersion, schemaVersion, tag, createdTicks, sectionCount);
            return (new SectionSaveFile(header, sections, path, usedBackup: false), formatVersion);
        }
        catch (SectionStoreException)
        {
            throw;
        }
        catch (EndOfStreamException ex)
        {
            throw new SectionStoreException(path, "文件截断（读取越界）", ex);
        }
        catch (Exception ex)
        {
            throw new SectionStoreException(path, $"解析失败：{ex.Message}", ex);
        }
    }

    private static void WriteHeader(BinaryWriter writer, SectionSaveHeader header, byte[] checksum)
    {
        byte[] tagBytes = Encoding.UTF8.GetBytes(header.Tag ?? "");
        writer.Write(Magic);
        writer.Write(header.FormatVersion);
        writer.Write(header.SchemaVersion);
        writer.Write(header.CreatedUtcTicks);
        writer.Write(header.SectionCount);
        writer.Write(tagBytes.Length);
        writer.Write(checksum);
        writer.Write(tagBytes);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* 清理失败不掩盖原始错误 */ }
    }
}
