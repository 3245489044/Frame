using MathematicalAlgorithms.Geometry;

namespace Modules.Frameworks.MotionKernel;

/// <summary>节点级动画状态：显形 / 分离 / 脉冲（只带标量，不带身份）。</summary>
public readonly record struct MotionState(float Reveal, float Separation, float Pulse);

/// <summary>
/// 节点级动画状态机：按 id 粘住，Revision 变化只影响新增/移除，在场项不重播。
/// <para>插值一律转调 <see cref="AssemblyMotion"/>（插值单源）；本类只持有"谁在动、动到哪"。</para>
/// <para>时长由构造注入（缺省 0.35s / 0.28s，与既有观感一致），改观感只改调用方参数，不改公式。</para>
/// </summary>
public sealed class MotionStateMachine
{
    private sealed class Entry
    {
        public double FirstSeen;
        public float Reveal;
        public float Separation;
        public float Pulse;
    }

    private readonly Dictionary<string, Entry> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MotionState> _current = new(StringComparer.Ordinal);
    private readonly float _revealSeconds;
    private readonly float _separationSeconds;
    private readonly float _pulseSeconds;
    private double _lastTime;

    public MotionStateMachine(
        float revealSeconds = 0.35f,
        float separationSeconds = 0.28f,
        float pulseSeconds = 0.6f)
    {
        _revealSeconds = revealSeconds <= 0f ? 0.35f : revealSeconds;
        _separationSeconds = separationSeconds <= 0f ? 0.28f : separationSeconds;
        _pulseSeconds = pulseSeconds <= 0f ? 0.6f : pulseSeconds;
    }

    /// <summary>本帧是否仍有项在过渡（调用方据此决定是否逐帧重建几何）。</summary>
    public bool IsAnimating { get; private set; }

    /// <summary>显形时长（秒）。</summary>
    public float RevealSeconds => _revealSeconds;

    /// <summary>分离时长（秒）。</summary>
    public float SeparationSeconds => _separationSeconds;

    /// <summary>
    /// 推进一帧：<paramref name="ids"/> 为本帧存活项（不在其中的项被移除），
    /// <paramref name="focusId"/> 为焦点项（分离），返回需要应用的动画（空字典 = 全部静置）。
    /// </summary>
    public IReadOnlyDictionary<string, MotionState> Advance(
        IEnumerable<string> ids, string? focusId, double time)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var alive = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();
        foreach (var id in ids)
        {
            if (string.IsNullOrEmpty(id)) continue;
            if (!alive.Add(id)) continue;
            ordered.Add(id);
        }

        Prune(alive);

        double dt = _lastTime <= 0.0 && time <= 0.0 ? 0.0 : Math.Max(0.0, time - _lastTime);
        _current.Clear();
        bool animating = false;

        foreach (var id in ordered)
        {
            if (!_states.TryGetValue(id, out var state))
            {
                state = new Entry { FirstSeen = time, Reveal = 0f, Separation = 0f, Pulse = 0f };
                _states[id] = state;
            }

            // 显形：首次出现 0 → 1；已在场项首帧即为 1（不重播）。
            if (state.Reveal < 1f)
            {
                state.Reveal = AssemblyMotion.Progress(time, state.FirstSeen, _revealSeconds);
                if (state.Reveal < 1f) animating = true;
            }

            // 分离/贴合：焦点项分离，其余贴合；按注入时长向目标收敛。
            float target = string.Equals(id, focusId, StringComparison.Ordinal) ? 1f : 0f;
            if (MathF.Abs(target - state.Separation) > 1e-4f)
            {
                float step = (float)(1.0 / _separationSeconds * dt);
                state.Separation = AssemblyMotion.Approach(state.Separation, target, step);
                animating = true;
            }

            // 脉冲：仅在调用方显式推进过时间时淡出（无消费者时恒为 0，零回归）。
            if (state.Pulse > 0f)
            {
                float decay = (float)(dt / _pulseSeconds);
                state.Pulse = MathF.Max(0f, state.Pulse - decay);
                if (state.Pulse > 0f) animating = true;
            }

            if (state.Reveal < 0.999f || state.Separation > 0.001f)
                _current[id] = new MotionState(state.Reveal, state.Separation, state.Pulse);
        }

        _lastTime = time;
        IsAnimating = animating;
        return _current;
    }

    /// <summary>复位（脱离/重新附着时清空，避免旧项状态串场）。</summary>
    public void Reset()
    {
        _states.Clear();
        _current.Clear();
        _lastTime = 0.0;
        IsAnimating = false;
    }

    private void Prune(HashSet<string> alive)
    {
        if (_states.Count == 0) return;

        List<string>? removed = null;
        foreach (var id in _states.Keys)
        {
            if (alive.Contains(id)) continue;
            (removed ??= new List<string>()).Add(id);
        }

        if (removed is null) return;
        foreach (var id in removed) _states.Remove(id);
    }
}
