namespace Modules.Compute.Budget;

/// <summary>
/// 写预算裁剪上限（元素数 / 分组数两个口径；阈值由调用方注入，本层不内置数值）。
/// </summary>
public readonly record struct TrimLimits(int MaxItems, int MaxGroups)
{
    /// <summary>负上限不可裁剪（无定义），fail-fast。</summary>
    public void Validate()
    {
        if (MaxItems < 0) throw new ArgumentOutOfRangeException(nameof(MaxItems), MaxItems, "裁剪上限不得为负。");
        if (MaxGroups < 0) throw new ArgumentOutOfRangeException(nameof(MaxGroups), MaxGroups, "裁剪上限不得为负。");
    }
}

/// <summary>一次裁剪的纯结论（<see cref="Dropped"/> = 实际移除元素数；<see cref="WithinBudget"/> = 终态是否满足双上限）。</summary>
public readonly record struct TrimResult(int Items, int Groups, int Dropped, bool WithinBudget);

/// <summary>
/// 优先级写预算裁剪（通用；纯算法，零领域类型）。
/// <para>与 <see cref="PayloadBudgetGate"/> 互补：后者只做档位/滞回判定（显式声明不裁剪），本类只做裁剪与记账。</para>
/// <para>规则：① 只裁叶子 —— 任何元素的稳定键出现在其它元素的父键上即受保护，不会被裁；
/// ② 受害者 = 未被保护的、优先级最低者；优先级相同时保留表尾者（与历史实现逐位一致：倒序扫描先遇到者胜）；
/// ③ 分组计数增量维护（每删一个只减一项），禁每次裁剪全量重算。</para>
/// <para><b>副作用</b>：<see cref="Apply{T}"/> 就地裁剪 <paramref name="items"/>；入参容器必须由调用方独占。</para>
/// </summary>
public static class PriorityTrim
{
    /// <summary>
    /// 按 <paramref name="limits"/> 就地裁剪，返回裁剪结论。
    /// </summary>
    /// <param name="items">待裁剪元素（调用方独占；本方法就地增删）。</param>
    /// <param name="limits">双上限声明。</param>
    /// <param name="key">稳定键（父保护判据载体；不得返回 null）。</param>
    /// <param name="parent">父键（null/空 = 根；父键命中的元素受保护）。</param>
    /// <param name="priority">优先级（越小越先被裁）。</param>
    /// <param name="group">分组键（对应 draw call 等分组口径；不得返回 null）。</param>
    public static TrimResult Apply<T>(
        IList<T> items,
        TrimLimits limits,
        Func<T, string> key,
        Func<T, string?> parent,
        Func<T, int> priority,
        Func<T, string> group)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(priority);
        ArgumentNullException.ThrowIfNull(group);
        limits.Validate();

        var parents = new HashSet<string>(StringComparer.Ordinal);
        var groupCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            _ = RequireNotNull(key(item), nameof(key));
            var parentKey = parent(item);
            if (!string.IsNullOrEmpty(parentKey)) parents.Add(parentKey);
            var groupKey = RequireNotNull(group(item), nameof(group));
            groupCounts[groupKey] = groupCounts.TryGetValue(groupKey, out var count) ? count + 1 : 1;
        }

        var dropped = 0;
        while (items.Count > limits.MaxItems || groupCounts.Count > limits.MaxGroups)
        {
            var victim = -1;
            var victimPriority = 0;
            for (var i = items.Count - 1; i >= 0; i--)
            {
                var candidate = items[i];
                if (parents.Contains(key(candidate))) continue;

                var candidatePriority = priority(candidate);
                if (victim < 0)
                {
                    victim = i;
                    victimPriority = candidatePriority;
                    continue;
                }

                // 同优先级保留先遇到者（倒序扫描 ⇒ 表尾者胜），与历史实现等价。
                if (candidatePriority >= victimPriority) continue;
                victim = i;
                victimPriority = candidatePriority;
            }

            // 全部受保护（容器链）：不再裁剪，由 WithinBudget=false 如实上报。
            if (victim < 0) break;

            var removed = items[victim];
            items.RemoveAt(victim);
            dropped++;

            var removedGroup = RequireNotNull(group(removed), nameof(group));
            if (!groupCounts.TryGetValue(removedGroup, out var remaining)) continue;
            if (remaining <= 1) groupCounts.Remove(removedGroup);
            else groupCounts[removedGroup] = remaining - 1;
        }

        var within = items.Count <= limits.MaxItems && groupCounts.Count <= limits.MaxGroups;
        return new TrimResult(items.Count, groupCounts.Count, dropped, within);
    }

    private static string RequireNotNull(string? value, string parameterName)
        => value ?? throw new ArgumentNullException(parameterName, "键选择器不得返回 null（裁剪判据载体不得缺失）。");
}
