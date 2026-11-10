#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Leveling;

/// <summary>
/// 受保护状态/资源的级别登记表（装配期登记，运行期只读）。
/// <para>未登记的资源 ⇒ 拒绝（<c>G-007</c>）；没有"默认最低级别"。</para>
/// </summary>
public sealed class LevelResourceRegistry
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>登记一个资源的最低可触碰级别；同一资源重复登记为不同级别 ⇒ 抛。</summary>
    /// <param name="resource">资源标识（如 <c>agent.session.state</c>）。</param>
    /// <param name="minimum">允许触碰的最低级别。</param>
    /// <param name="ruleId">登记依据（出现在违规里）。</param>
    public LevelResourceRegistry Register(string resource, Level minimum, string ruleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);

        if (_entries.TryGetValue(resource, out var existing))
        {
            if (existing.Minimum != minimum)
            {
                throw new InvalidOperationException(
                    $"资源 '{resource}' 重复登记为不同最低级别："
                    + $"{LevelFacts.Name(existing.Minimum)}（{existing.RuleId}） / {LevelFacts.Name(minimum)}（{ruleId}）");
            }

            return this;
        }

        _entries[resource] = new Entry(minimum, ruleId);
        return this;
    }

    /// <summary>查询资源最低级别与登记依据。</summary>
    public bool TryGet(string resource, out Level minimum, out string ruleId)
    {
        if (_entries.TryGetValue(resource, out var entry))
        {
            minimum = entry.Minimum;
            ruleId = entry.RuleId;
            return true;
        }

        minimum = default;
        ruleId = string.Empty;
        return false;
    }

    /// <summary>已登记资源数（诊断用）。</summary>
    public int Count => _entries.Count;

    private sealed record Entry(Level Minimum, string RuleId);
}
