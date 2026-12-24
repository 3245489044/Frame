using System;
using System.Collections.Generic;
using System.Globalization;

namespace Plate.Distill;

/// <summary>简单 key=value 配置文本解析与规范读取（忽略空行/# 注释/[section]）；非法值记录 warning 并回退。</summary>
public sealed class KeyValueConfig
{
    private readonly Dictionary<string, string> _values;

    private KeyValueConfig(Dictionary<string, string> values) => _values = values;

    public static KeyValueConfig Parse(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return new KeyValueConfig(result);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('[')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
            result[key] = value;
        }
        return new KeyValueConfig(result);
    }

    public IReadOnlyDictionary<string, string> Values => _values;

    public void Set(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        _values[key.Trim()] = value?.Trim() ?? string.Empty;
    }

    public string Get(string key, string fallback)
        => _values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;

    public int GetInt(string key, int fallback, int min, ICollection<string>? warnings = null)
    {
        var raw = Get(key, string.Empty);
        if (raw.Length == 0) return fallback;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= min)
            return n;
        warnings?.Add($"invalid {key}='{raw}', fallback={fallback}");
        return fallback;
    }

    public bool GetBool(string key, bool fallback, ICollection<string>? warnings = null)
    {
        if (!_values.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value)) return fallback;
        var raw = value.Trim().ToLowerInvariant();
        if (raw is "true" or "1" or "yes" or "on") return true;
        if (raw is "false" or "0" or "no" or "off") return false;
        warnings?.Add($"invalid {key}='{value.Trim()}', fallback={fallback.ToString().ToLowerInvariant()}");
        return fallback;
    }
}
