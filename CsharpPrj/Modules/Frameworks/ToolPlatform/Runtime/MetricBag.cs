using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>指标键值袋：Ordinal 键比较 + culture 不变数值格式化；链式装填，<see cref="Build"/> 返回只读快照。</summary>
public sealed class MetricBag
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public MetricBag Count(string key, long value)
    {
        _values[key] = TextHelpers.Of(value);
        return this;
    }

    /// <summary>文本指标；null 值落空串（键保留）。</summary>
    public MetricBag Text(string key, string? value)
    {
        _values[key] = value ?? string.Empty;
        return this;
    }

    /// <summary>计数 +1（既有值按 Invariant 整数解析，非整数视为 0）。</summary>
    public MetricBag Increment(string key)
    {
        long current = 0;
        if (_values.TryGetValue(key, out var raw) &&
            long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            current = parsed;
        }

        _values[key] = TextHelpers.Of(current + 1);
        return this;
    }

    public MetricBag Merge(IReadOnlyDictionary<string, string> source)
    {
        if (source is null) return this;
        foreach (var pair in source)
            _values[pair.Key] = pair.Value ?? string.Empty;
        return this;
    }

    public IReadOnlyDictionary<string, string> Build()
        => new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(_values, StringComparer.Ordinal));
}
