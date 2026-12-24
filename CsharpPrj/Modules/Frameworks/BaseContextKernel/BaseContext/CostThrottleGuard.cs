namespace Modules.Frameworks.BaseContextKernel;

/// <summary>
/// 进程内成本动作节流：按 scope+budget 冷却与按 budget 每小时上限守卫，成功才消耗额度。
/// 纯内存、线程安全；不发 IO，不解释动作语义。
/// </summary>
public sealed class CostThrottleGuard
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _cooldown = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DateTimeOffset>> _fires = new(StringComparer.Ordinal);

    public bool TryAcquire(
        string scopeKey,
        string budgetKey,
        int cooldownHours,
        int maxPerHour,
        DateTimeOffset now,
        out string? suppressReason)
    {
        suppressReason = null;
        var budget = string.IsNullOrWhiteSpace(budgetKey) ? "default" : budgetKey.Trim();
        var scope = string.IsNullOrWhiteSpace(scopeKey) ? "global" : scopeKey.Trim();
        var cooldownKey = budget + "|" + scope;
        lock (_gate)
        {
            if (cooldownHours > 0 && _cooldown.TryGetValue(cooldownKey, out var last) &&
                now - last < TimeSpan.FromHours(cooldownHours))
            {
                suppressReason = "cooldown";
                return false;
            }
            if (!_fires.TryGetValue(budget, out var fires))
            {
                fires = new List<DateTimeOffset>();
                _fires[budget] = fires;
            }
            fires.RemoveAll(at => now - at >= TimeSpan.FromHours(1));
            if (maxPerHour > 0 && fires.Count >= maxPerHour)
            {
                suppressReason = "budget";
                return false;
            }
            fires.Add(now);
            _cooldown[cooldownKey] = now;
            return true;
        }
    }
}
