using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Modules.Frameworks.ToolPlatform;

public sealed record SectionedConfigEntry(string Section, string Key, string Value);

/// <summary>方括号分节 + key=value 配置文本解析（支持 # 与 // 注释），供运行时策略声明文件复用。</summary>
public static class SectionedConfigParser
{
    public static IReadOnlyList<SectionedConfigEntry> Parse(string text, string rootSection = "Root")
    {
        var result = new List<SectionedConfigEntry>();
        var section = string.IsNullOrWhiteSpace(rootSection) ? "Root" : rootSection;
        foreach (var raw in (text ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (line.StartsWith('['))
            {
                var end = line.IndexOf(']');
                if (end > 1) section = line[1..end].Trim();
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            result.Add(new SectionedConfigEntry(section, key, value));
        }
        return result;
    }

    public static string? FindValue(IReadOnlyList<SectionedConfigEntry> entries, string section, string key)
    {
        foreach (var entry in entries)
        {
            if (!string.Equals(entry.Section, section, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase)) continue;
            return entry.Value;
        }
        return null;
    }
}

/// <summary>配置标量解析与按范围 clamp：解析失败回退默认值。</summary>
public static class ConfigScalarParser
{
    public static int Int(string? raw, int fallback, int min, int max)
        => int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, min, max) : fallback;

    public static long Long(string? raw, long fallback, long min, long max)
        => long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, min, max) : fallback;

    public static decimal Decimal(string? raw, decimal fallback, decimal min, decimal max)
        => decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, min, max) : fallback;

    public static double Double(string? raw, double fallback, double min, double max)
        => double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && !double.IsNaN(value)
            ? Math.Clamp(value, min, max)
            : fallback;

    public static bool Bool(string? raw, bool fallback)
    {
        if (raw is null) return fallback;
        if (bool.TryParse(raw, out var parsed)) return parsed;
        if (raw is "1" or "yes" or "on") return true;
        if (raw is "0" or "no" or "off") return false;
        return fallback;
    }
}

/// <summary>按文件 mtime + 长度失效的解析结果缓存；加载异常由调用方处理且不写缓存。</summary>
public sealed class FileBackedCache<T> where T : class
{
    private readonly record struct Entry(DateTime WriteUtc, long Length, T Value);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Entry> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    public T? GetOrLoad(string path, Func<string, T?> loader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(loader);
        var info = new FileInfo(path);
        if (_entries.TryGetValue(path, out var cached)
            && cached.WriteUtc == info.LastWriteTimeUtc && cached.Length == info.Length)
            return cached.Value;
        var text = AtomicFileStore.ReadText(path, attempts: 1) ?? string.Empty;
        var value = loader(text);
        if (value is not null)
            _entries[path] = new Entry(info.LastWriteTimeUtc, info.Length, value);
        return value;
    }

    public void Invalidate(string? path = null)
    {
        if (string.IsNullOrWhiteSpace(path)) _entries.Clear();
        else _entries.TryRemove(path!, out _);
    }
}
