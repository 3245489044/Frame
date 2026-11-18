using MathematicalAlgorithms.Geometry;

namespace Modules.Frameworks.MotionKernel;

/// <summary>节点级动画状态：显形 / 分离 / 脉冲（只带标量，不带身份）。</summary>
public readonly record struct MotionState(float Reveal, float Separation, float Pulse);

/// <summary>
/// 节点级动画状态机：按 id 粘住，Revision 变化只影响新增/移除，在场项不重播。
/// <para>插值一律转调 <see cref="AssemblyMotion"/>（插值单源）；本类只持有"谁在动、动到哪"。</para>
/// <para>时间推进单源：本类只消费调用方注入的 <c>dt</c>（来自 <see cref="MotionClock"/>），不自己保存上一帧时间；
/// 绝对时间 <c>time</c> 只用于显形的首帧参照。</para>
/// <para>时长由构造注入（观感常量见 <see cref="MotionDefaults"/>），改观感只改常量或调用方参数，不改公式。</para>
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

    public MotionStateMachine(
        float revealSeconds,
        float separationSeconds,
        float pulseSeconds)
    {
        _revealSeconds = revealSeconds <= 0f ? MotionDefaults.RevealSeconds : revealSeconds;
        _separationSeconds = separationSeconds <= 0f ? MotionDefaults.SeparationSeconds : separationSeconds;
        _pulseSeconds = pulseSeconds <= 0f ? MotionDefaults.PulseSeconds : pulseSeconds;
    }

    /// <summary>本帧是否仍有项在过渡（调用方据此决定是否逐帧重建几何）。</summary>
    public bool IsAnimating { get; private set; }

    /// <summary>显形时长（秒）。</summary>
    public float RevealSeconds => _revealSeconds;

    /// <summary>分离时长（秒）。</summary>
    public float SeparationSeconds => _separationSeconds;

    /// <summary>
    /// 推进一帧：<paramref name="ids"/> 为本帧存活项（不在其中的项被移除），
    /// <paramref name="focusId"/> 为焦点项（分离），<paramref name="time"/> 为绝对时间（仅显形首帧参照），
    /// <paramref name="dt"/> 为本帧增量（唯一时间推进来源，调用方从 <see cref="MotionClock"/> 取）。
    /// 返回需要应用的动画（空字典 = 全部静置）。
    /// </summary>
    public IReadOnlyDictionary<string, MotionState> Advance(
        IEnumerable<string> ids, string? focusId, double time, double dt)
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

        // 首帧 dt = 0（无参照帧）：分离/脉冲不瞬跳，与 MotionClock 同语义。
        if (dt < 0.0) dt = 0.0;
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

        IsAnimating = animating;
        return _current;
    }

    /// <summary>复位（脱离/重新附着时清空，避免旧项状态串场）。</summary>
    public void Reset()
    {
        _states.Clear();
        _current.Clear();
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
