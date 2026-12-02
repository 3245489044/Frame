#nullable enable

using System.Collections.Generic;
using System.Linq;

namespace FrontEndDriven.Shared.Utils;

public static class PropertyComparer
{
    public static bool Equal(Dictionary<string, object?>? a, Dictionary<string, object?>? b)
    {
        var aToB = GetChangedProperties(a, b);
        var bToA = GetChangedProperties(b, a);
        return aToB.Count == 0 && bToA.Count == 0;
    }

    public static Dictionary<string, object?> GetChangedProperties(
        Dictionary<string, object?>? current,
        Dictionary<string, object?>? target)
    {
        var changed = new Dictionary<string, object?>();

        if (current == null && target == null) return changed;

        if (target != null)
        {
            foreach (var (key, targetValue) in target)
            {
                if (current != null && current.TryGetValue(key, out var currentValue))
                {
                    if (!Equals(currentValue, targetValue))
                    {
                        changed[key] = targetValue;
                    }
                }
                else
                {
                    changed[key] = targetValue;
                }
            }
        }

        // 目标已删除的键必须进入差异集（值为 null = 回退到控件默认）：
        // 只遍历 target 会让 FontBold=true→false、Dock/Anchor 取消等「键消失」的变更永不生效
        // （差异为空 ⇒ 循环 continue、基线不更新 ⇒ 物理属性永久保持旧值）。
        if (current != null)
        {
            foreach (var key in current.Keys)
            {
                if (target == null || !target.ContainsKey(key))
                    changed[key] = null;
            }
        }

        return changed;
    }
}