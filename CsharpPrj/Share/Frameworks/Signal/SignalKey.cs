using System;

namespace Share.Signal;

/// <summary>
/// 信号幂等键（SCF SC-I3）：<c>(Scope, Target, Kind)</c>，可携带因果域 <c>(TraceId, Hop)</c>。
/// <para><c>Target</c> 必须来自 DTC 归一后的 <c>TargetRef.Value</c>（禁实例键/幽灵键直接入键）。</para>
/// <para><c>TraceId/Hop</c> 非空时参与键：同一因果链同一次跳转的重复信号被去重；换 target/kind 不能绕过预算。</para>
/// </summary>
public readonly record struct SignalKey(string Scope, string Target, string Kind)
{
    /// <summary>自触发因果链键（OriginTraceId；空 = 不参与键，兼容旧键形态）。</summary>
    public string TraceId { get; init; } = string.Empty;

    /// <summary>因果跳数（0 = 不参与键，兼容旧键形态）。</summary>
    public int Hop { get; init; }

    /// <summary>稳定文本形态（持久化/日志；分隔符不参与业务键）。</summary>
    public string Value => HasCausal
        ? $"{Scope}\u001f{Target}\u001f{Kind}\u001f{TraceId}\u001f{Hop}"
        : $"{Scope}\u001f{Target}\u001f{Kind}";

    /// <summary>是否携带因果域（决定键文本是否含 TraceId/Hop 两段）。</summary>
    public bool HasCausal => !string.IsNullOrWhiteSpace(TraceId) || Hop != 0;

    /// <summary>是否完整（三段均非空）。</summary>
    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(Scope)
        && !string.IsNullOrWhiteSpace(Target)
        && !string.IsNullOrWhiteSpace(Kind);

    /// <summary>从三段构造（空白段原样保留，由 <see cref="IsComplete"/> 判定）。</summary>
    public static SignalKey Of(string? scope, string? target, string? kind)
        => new(scope ?? string.Empty, target ?? string.Empty, kind ?? string.Empty);

    /// <summary>从三段 + 因果域构造（TraceId 空且 Hop=0 ⇒ 与三段键等价）。</summary>
    public static SignalKey Of(string? scope, string? target, string? kind, string? traceId, int hop)
        => new(scope ?? string.Empty, target ?? string.Empty, kind ?? string.Empty)
        {
            TraceId = traceId ?? string.Empty,
            Hop = hop,
        };

    public override string ToString() => Value;
}
