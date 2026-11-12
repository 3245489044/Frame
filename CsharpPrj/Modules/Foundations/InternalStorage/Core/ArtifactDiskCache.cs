using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Modules.InternalStorage.Core;

/// <summary>
/// 内容寻址的磁盘工件缓存：按调用方给的键把字节块落盘，命中即免去重新生成。
/// <para>
/// 只做文件层机制：键怎么组成、缓存目录、文件名前缀/扩展名、开关变量名都由调用方给；
/// 本类不认识任何具体产物格式，也不校验内容有效性。
/// </para>
/// <para>
/// <b>失败必须静默</b>：读/写/清理临时文件任一步异常都退回「未命中」，只记数不抛出——
/// 缓存不得让宿主启动或主流程失败。计数（Hits/Misses/WriteFailures）是静默的显式出口，不是吞异常。
/// </para>
/// </summary>
public sealed class ArtifactDiskCache
{
    private readonly string? _directory;
    private readonly string _filePrefix;
    private readonly string _extension;
    private readonly bool _enabled;
    private long _hits;
    private long _misses;
    private long _writeFailures;

    /// <param name="directory">缓存目录；为 null 表示不可用（永远未命中、不写）。</param>
    /// <param name="filePrefix">文件名前缀（键之前）。</param>
    /// <param name="extension">文件名扩展名（含点）。</param>
    /// <param name="switchVariable">开关环境变量名：未设置/空 = 开启，0/false/off/no = 关闭。</param>
    public ArtifactDiskCache(string? directory, string filePrefix, string extension, string switchVariable)
    {
        _directory = directory;
        _filePrefix = filePrefix;
        _extension = extension;
        _enabled = ResolveEnabled(switchVariable);
    }

    /// <summary>目录可用且开关打开；关闭态下读写都直接视为未命中/不落盘。</summary>
    public bool Enabled => _enabled && _directory is not null;

    /// <summary>
    /// 低频观察点（阶段名、耗时毫秒、判读明细）：宿主接到启动日志即可看到命中/未命中与各阶段耗时。
    /// <para>未接线时完全静默（默认）；回调自身异常不得外溢到调用方。</para>
    /// </summary>
    public Action<string, long, string?>? Observe { get; set; }

    /// <summary>读取成功次数（诊断）。</summary>
    public long Hits => Interlocked.Read(ref _hits);

    /// <summary>读取未命中/失败次数（诊断）。</summary>
    public long Misses => Interlocked.Read(ref _misses);

    /// <summary>写盘失败次数（诊断；失败不影响主流程）。</summary>
    public long WriteFailures => Interlocked.Read(ref _writeFailures);

    /// <summary>内容键：SHA256(载荷字节)。</summary>
    public static string KeyOf(ReadOnlySpan<byte> payload)
        => Convert.ToHexString(SHA256.HashData(payload));

    /// <summary>
    /// 内容键：SHA256(各分段以 \0 连接后的 UTF-8)。
    /// <para>分段由调用方按「影响产物的全部输入」给出；用 \0 分隔避免任意文本直接拼接产生同键。</para>
    /// </summary>
    public static string KeyOf(params string[] parts)
        => KeyOf(Encoding.UTF8.GetBytes(string.Join('\u0000', parts)));

    /// <summary>尝试读取；未开启/文件缺失/读取异常 ⇒ false（记一次未命中，调用方继续正常生成）。</summary>
    public bool TryRead(string key, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (!Enabled) return false;

        try
        {
            var path = Path.Combine(_directory!, _filePrefix + key + _extension);
            if (!File.Exists(path))
            {
                Interlocked.Increment(ref _misses);
                return false;
            }

            bytes = File.ReadAllBytes(path);
            Interlocked.Increment(ref _hits);
            return true;
        }
        catch
        {
            Interlocked.Increment(ref _misses);
            bytes = Array.Empty<byte>();
            return false;
        }
    }

    /// <summary>原子写（临时文件 + 覆盖移动）；任何失败只记账，不抛出。</summary>
    public void TryWrite(string key, ReadOnlySpan<byte> bytes)
    {
        if (!Enabled || bytes.Length == 0) return;

        string? temporary = null;
        try
        {
            Directory.CreateDirectory(_directory!);
            var path = Path.Combine(_directory!, _filePrefix + key + _extension);
            temporary = path + "." + Environment.ProcessId + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            Interlocked.Increment(ref _writeFailures);
            if (temporary is not null)
            {
                try { File.Delete(temporary); } catch { /* 静默：缓存失败不影响主流程 */ }
            }
        }
    }

    /// <summary>命中/未命中/写失败各落一条（低频；耗时由调用方给）。</summary>
    public void Report(string stage, long elapsedMs, string? detail)
    {
        try { Observe?.Invoke(stage, elapsedMs, detail); }
        catch { /* 观察点自身异常不得影响调用方 */ }
    }

    private static bool ResolveEnabled(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(value)) return true;
        return value.Trim().ToLowerInvariant() switch
        {
            "0" or "false" or "off" or "no" => false,
            _ => true,
        };
    }
}
