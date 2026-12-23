#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>
/// 通用派发守卫状态：按规则/作用域/事件键实施同事件去重、冷却窗口与单次运行预算。
/// 纯内存、零存储 IO；进程共享实例由宿主按自身范围键获取。
/// </summary>
public class DispatchGuardState
{
    private const int MaxTrackedKeys = 2048;
    private static readonly TimeSpan RunActionWindow = TimeSpan.FromHours(1);
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastRuleFire = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastRuleEvent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _runActionCount = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _runActionLastAt = new(StringComparer.Ordinal);

    public TimeSpan Cooldown { get; init; } = TimeSpan.FromMinutes(5);
    public int MaxActionsPerRun { get; init; } = 16;

    public bool TryAcquire(
        string ruleId,
        string scopeKey,
        string eventKey,
        DateTimeOffset now,
        out string? suppressReason)
    {
        suppressReason = null;
        var normalizedEvent = (eventKey ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(normalizedEvent)) normalizedEvent = "unspecified";
        var ruleKey = (ruleId ?? string.Empty) + "|" + (scopeKey ?? string.Empty);
        var eventKeyFull = ruleKey + "|" + normalizedEvent;
        var runKey = (scopeKey ?? string.Empty) + "|" + normalizedEvent;

        lock (_gate)
        {
            PruneExpired(now);
            if (_lastRuleEvent.ContainsKey(eventKeyFull))
            {
                suppressReason = "duplicate-event";
                return false;
            }
            if (Cooldown > TimeSpan.Zero &&
                _lastRuleFire.TryGetValue(ruleKey, out var lastFire) &&
                now - lastFire < Cooldown)
            {
                suppressReason = "cooldown";
                return false;
            }
            var count = _runActionCount.TryGetValue(runKey, out var existing) ? existing : 0;
            if (count >= MaxActionsPerRun)
            {
                suppressReason = "budget";
                return false;
            }
            _lastRuleEvent[eventKeyFull] = now;
            _lastRuleFire[ruleKey] = now;
            _runActionCount[runKey] = count + 1;
            _runActionLastAt[runKey] = now;
            return true;
        }
    }

    private void PruneExpired(DateTimeOffset now)
    {
        var dedupeWindow = Cooldown > TimeSpan.Zero ? Cooldown : TimeSpan.FromMinutes(5);
        RemoveOlderThan(_lastRuleEvent, now, dedupeWindow);
        RemoveOlderThan(_lastRuleFire, now, Cooldown > TimeSpan.Zero ? Cooldown * 2 : TimeSpan.FromMinutes(10));
        foreach (var expired in _runActionLastAt.Where(p => now - p.Value > RunActionWindow).Select(p => p.Key).ToList())
        {
            _runActionLastAt.Remove(expired);
            _runActionCount.Remove(expired);
        }
        TrimCapacity(_lastRuleEvent);
        TrimCapacity(_lastRuleFire);
        TrimCapacity(_runActionCount, _runActionLastAt);
    }

    private static void RemoveOlderThan(Dictionary<string, DateTimeOffset> map, DateTimeOffset now, TimeSpan window)
    {
        if (map.Count == 0) return;
        foreach (var expired in map.Where(p => now - p.Value >= window).Select(p => p.Key).ToList())
            map.Remove(expired);
    }

    private static void TrimCapacity(Dictionary<string, DateTimeOffset> map)
    {
        if (map.Count <= MaxTrackedKeys) return;
        foreach (var key in map.OrderBy(p => p.Value).Take(map.Count - MaxTrackedKeys / 2).Select(p => p.Key).ToList())
            map.Remove(key);
    }

    private static void TrimCapacity(Dictionary<string, int> counts, Dictionary<string, DateTimeOffset> timestamps)
    {
        if (counts.Count <= MaxTrackedKeys) return;
        foreach (var key in counts.Keys
                     .Where(k => !timestamps.ContainsKey(k))
                     .Take(counts.Count - MaxTrackedKeys / 2)
                     .ToList())
            counts.Remove(key);
    }
}
