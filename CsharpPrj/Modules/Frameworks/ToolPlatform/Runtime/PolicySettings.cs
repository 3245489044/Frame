using System;
using System.Collections.Generic;
using System.Globalization;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>分层策略设置容器：按层覆盖并记录来源，带范围 clamp 告警与类型化读取。</summary>
public sealed class PolicySettings
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sources = new(StringComparer.Ordinal);
    private readonly List<string> _warnings = new();

    public IReadOnlyDictionary<string, object?> Values => _values;
    public IReadOnlyDictionary<string, string> Sources => _sources;
    public IReadOnlyList<string> Warnings => _warnings;

    public void Set(string key, object? value, string source)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentException.ThrowIfNullOrEmpty(source);
        _values[key] = value;
        _sources[key] = source;
    }

    public void AddWarning(string warning)
    {
        if (!string.IsNullOrWhiteSpace(warning)) _warnings.Add(warning);
    }

    public void SetInt(string layer, string key, int value, int min, int max, string warningPrefix = "policy")
    {
        var clamped = Math.Clamp(value, min, max);
        if (clamped != value)
            _warnings.Add($"{warningPrefix}_clamped:{key}:{value.ToString(CultureInfo.InvariantCulture)}->{clamped.ToString(CultureInfo.InvariantCulture)}");
        Set(key, clamped, layer);
    }

    public void SetLong(string layer, string key, long value, long min, long max, string warningPrefix = "policy")
    {
        var clamped = Math.Clamp(value, min, max);
        if (clamped != value)
            _warnings.Add($"{warningPrefix}_clamped:{key}:{value.ToString(CultureInfo.InvariantCulture)}->{clamped.ToString(CultureInfo.InvariantCulture)}");
        Set(key, clamped, layer);
    }

    public void SetDecimal(string layer, string key, decimal value, decimal min, decimal max, string warningPrefix = "policy")
    {
        var clamped = Math.Clamp(value, min, max);
        if (clamped != value)
            _warnings.Add($"{warningPrefix}_clamped:{key}:{value.ToString(CultureInfo.InvariantCulture)}->{clamped.ToString(CultureInfo.InvariantCulture)}");
        Set(key, clamped, layer);
    }

    public int GetInt(string key, int fallback) => _values.TryGetValue(key, out var value) && value is int i ? i : fallback;

    public long GetLong(string key, long fallback) => _values.TryGetValue(key, out var value) && value is long l ? l : fallback;

    public decimal GetDecimal(string key, decimal fallback) => _values.TryGetValue(key, out var value) && value is decimal d ? d : fallback;

    public bool GetBool(string key, bool fallback) => _values.TryGetValue(key, out var value) && value is bool b ? b : fallback;

    public string GetString(string key, string fallback) => _values.TryGetValue(key, out var value) && value is string s ? s : fallback;
}
