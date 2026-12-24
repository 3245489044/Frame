using System;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// 通用文件原子读写基元：同目录临时文件 + 覆盖移动的原子写、可重试读取、no-clobber 创建与 best-effort 删除。
/// 不绑定任何业务 JSON 结构或错误码；调用方在适配层映射领域错误与序列化。
/// </summary>
public static class AtomicFileStore
{
    public const int DefaultReadAttempts = 3;
    public const int DefaultRetryDelayMs = 25;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string TempPath(string path)
        => $"{path}.{Environment.ProcessId}.tmp";

    /// <summary>原子写文本：临时文件写成功后覆盖移动到目标；失败清理临时文件并返回 false。</summary>
    public static bool TryWriteAtomic(string path, string text)
    {
        var bytes = Utf8NoBom.GetBytes(text ?? string.Empty);
        return TryWriteAtomicBytes(path, bytes);
    }

    /// <summary>原子写文本（失败即抛 <see cref="IOException"/>）。</summary>
    public static void WriteAtomic(string path, string text)
    {
        if (!TryWriteAtomic(path, text))
            throw new IOException($"atomic-write-failed:{path}");
    }

    /// <summary>原子写字节：临时文件写成功后覆盖移动到目标；失败清理临时文件并返回 false。</summary>
    public static bool TryWriteAtomicBytes(string path, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(bytes);
        var directory = Path.GetDirectoryName(path);
        var temp = TempPath(path);
        try
        {
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (IOException)
        {
            TryDelete(temp);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            TryDelete(temp);
            return false;
        }
    }

    /// <summary>原子写字节（失败即抛 <see cref="IOException"/>）。</summary>
    public static void WriteAtomicBytes(string path, byte[] bytes)
    {
        if (!TryWriteAtomicBytes(path, bytes))
            throw new IOException($"atomic-write-failed:{path}");
    }

    /// <summary>
    /// 可重试读文本：文件不存在返回 null；IO/权限异常按 <paramref name="attempts"/> 重试后抛出最后一次异常。
    /// </summary>
    public static string? ReadText(string? path, int attempts = 1)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var maxAttempts = Math.Max(1, attempts);
        Exception? last = null;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                return File.ReadAllText(path!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                if (attempt + 1 < maxAttempts)
                    Thread.Sleep(DefaultRetryDelayMs);
            }
        }
        if (last is not null)
            ExceptionDispatchInfo.Capture(last).Throw();
        throw new IOException($"read-failed:{path}");
    }

    /// <summary>可重试读文本（账本口径）：缺失或重试耗尽后统一返回 null。</summary>
    public static string? ReadTextOrNull(string? path, int attempts = DefaultReadAttempts)
    {
        try
        {
            return ReadText(path, attempts);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>no-clobber 创建并写入文本：目标已存在或写入失败返回 false。</summary>
    public static bool TryWriteNew(string path, string text)
    {
        var bytes = Utf8NoBom.GetBytes(text ?? string.Empty);
        return TryWriteNewBytes(path, bytes);
    }

    /// <summary>no-clobber 创建并写入字节：目标已存在或写入失败返回 false。</summary>
    public static bool TryWriteNewBytes(string path, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(bytes);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>best-effort 删除文件；成功或文件不存在返回 false（仅实际删除返回 true）。</summary>
    public static bool TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
