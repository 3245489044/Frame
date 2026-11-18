namespace Modules.Frameworks.MotionKernel;

/// <summary>
/// 每帧动画预算：超限按优先度裁剪，返回被裁项（可见化，不静默丢）。
/// <para>裁剪顺序 = 优先度高者保留；同优先度按 id 序（确定性，禁集合迭代序）。</para>
/// </summary>
public sealed class MotionBudget
{
    private readonly int _maxItemsPerFrame;

    public MotionBudget(int maxItemsPerFrame)
    {
        if (maxItemsPerFrame <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxItemsPerFrame), "每帧预算须为正整数");
        _maxItemsPerFrame = maxItemsPerFrame;
    }

    /// <summary>每帧上限。</summary>
    public int MaxItemsPerFrame => _maxItemsPerFrame;

    /// <summary>按预算裁剪，返回被裁项 id（空集合 = 未裁剪）。</summary>
    public IReadOnlyList<string> Apply(IReadOnlyList<(string Id, int Priority)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count <= _maxItemsPerFrame) return Array.Empty<string>();

        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items
                     .OrderByDescending(static x => x.Priority)
                     .ThenBy(static x => x.Id, StringComparer.Ordinal)
                     .Take(_maxItemsPerFrame))
        {
            keep.Add(item.Id);
        }

        var dropped = new List<string>(items.Count - keep.Count);
        foreach (var item in items)
        {
            if (!keep.Contains(item.Id)) dropped.Add(item.Id);
        }

        return dropped;
    }
}
