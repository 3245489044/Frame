namespace Modules.Threading.Orchestration;

/// <summary>
/// 代际交付门：同一合并键只接受递增代际（INV-10/INV-4）。
/// <para>复用语义对齐 <see cref="GenerationJobScheduler"/> 的 latest 判定；UI 交付回调里须再次检查，
/// 防「投递期间又出新帧」。</para>
/// </summary>
public sealed class GenerationGate
{
    private readonly Dictionary<string, long> _last = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    /// <summary>尝试接受一个代际：&gt; 已交付值则接受并推进；否则拒绝（过期/回退）。</summary>
    public bool TryAccept(string key, long generation)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_sync)
        {
            if (_last.TryGetValue(key, out var last) && generation <= last) return false;
            _last[key] = generation;
            return true;
        }
    }

    /// <summary>已交付代际（从未交付 ⇒ 0）。</summary>
    public long LastDelivered(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_sync)
        {
            return _last.TryGetValue(key, out var last) ? last : 0L;
        }
    }

    /// <summary>重置某键（键生命周期结束/窗口关闭时调用，避免字典长存）。</summary>
    public void Reset(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_sync)
        {
            _last.Remove(key);
        }
    }
}
