using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>运行期命名计数器累加器：替代散落的局部计数变量，按名累加并输出只读快照。</summary>
public sealed class RunCounters
{
    private readonly Dictionary<string, long> _counters = new(StringComparer.Ordinal);

    public long Increment(string name, long delta = 1) => Add(name, delta);

    public long Add(string name, long delta = 1)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        _counters.TryGetValue(name, out var current);
        var next = current + delta;
        _counters[name] = next;
        return next;
    }

    public long Get(string name) => _counters.TryGetValue(name, out var value) ? value : 0;

    public IReadOnlyDictionary<string, long> Snapshot()
        => new ReadOnlyDictionary<string, long>(new Dictionary<string, long>(_counters, StringComparer.Ordinal));
}
