#nullable enable

using System;

namespace Share.Conversation.Rendering.Surface;

/// <summary>
/// 状态单元（写前比较的唯一实现）：同一状态重复设置必须**幂等**，避免「重复刷新 = 重复写属性」。
/// <para>只保存状态事实与写入计数，不持有任何载体对象、不触发刷新/重绘/重投影。</para>
/// </summary>
public sealed class VisualStateCell
{
    private readonly object _gate = new();
    private ResolvedVisualState _current = ResolvedVisualState.None;

    /// <summary>当前生效状态（默认 = <see cref="ResolvedVisualState.None"/>）。</summary>
    public ResolvedVisualState Current
    {
        get
        {
            lock (_gate) return _current;
        }
    }

    /// <summary>真实写入次数（状态集变化才 +1）。</summary>
    public long Writes { get; private set; }

    /// <summary>被写前比较抑制的次数（状态集相同）。</summary>
    public long Suppressed { get; private set; }

    /// <summary>写入新状态（状态集相同 ⇒ 抑制，返回 false）。</summary>
    /// <param name="next">合并器输出。</param>
    public bool TryApply(ResolvedVisualState next)
    {
        ArgumentNullException.ThrowIfNull(next);

        lock (_gate)
        {
            if (Same(_current, next))
            {
                Suppressed++;
                return false;
            }

            _current = next;
            Writes++;
            return true;
        }
    }

    /// <summary>由节点态合并并写入（载体投影入口）。</summary>
    /// <param name="state">节点态。</param>
    /// <param name="capabilities">载体能力位（null ⇒ 全能力）。</param>
    public bool TryApply(UiNodeState state, VisualCapabilities? capabilities = null)
        => TryApply(UiNodeVisualStates.Resolve(state, capabilities));

    /// <summary>状态集与降级原因都相同 ⇒ 视为同一状态（不比较 <see cref="VisualState.Effective"/> 之外的派生值）。</summary>
    private static bool Same(ResolvedVisualState left, ResolvedVisualState right)
    {
        if (left.Effective != right.Effective) return false;
        if (!string.Equals(left.DegradationReason, right.DegradationReason, StringComparison.Ordinal)) return false;
        if (left.States.Count != right.States.Count) return false;
        for (var i = 0; i < left.States.Count; i++)
        {
            if (left.States[i] != right.States[i]) return false;
        }

        return true;
    }
}
