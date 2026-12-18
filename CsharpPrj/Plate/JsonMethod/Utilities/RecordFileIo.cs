using System;
using System.IO;
using System.Text;

namespace Plate.JsonMethod.Utilities;

/// <summary>记录文件原子写唯一实现：同目录临时文件 + 覆盖移动；失败清理临时文件。</summary>
public static class RecordFileIo
{
    public static string TempPath(string path)
        => $"{path}.{Environment.ProcessId}.tmp";

    public static bool TryWriteAtomic(string path, string text)
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text ?? string.Empty);
        return TryWriteAtomicBytes(path, bytes);
    }

    public static void WriteAtomic(string path, string text)
    {
        if (!TryWriteAtomic(path, text))
            throw new IOException($"原子写入失败：{path}");
    }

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

    public static void WriteAtomicBytes(string path, byte[] bytes)
    {
        if (!TryWriteAtomicBytes(path, bytes))
            throw new IOException($"原子写入失败：{path}");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 临时文件清理失败不掩盖写失败本身。
        }
    }
}
