#nullable enable

namespace Modules.Gather;

/// <summary>聚拢生产结果语义：区分合法值/合法空/源不可用，防止未装配被压平成空集合。</summary>
public enum GatherValueState
{
    /// <summary>有权威值（可包含 null 值，但 null 不进入共享缓存）。</summary>
    Ok,

    /// <summary>源已就绪且读取成功，但结果为空集合。</summary>
    Empty,

    /// <summary>源未装配/能力未就绪/不可判定；不可消费、不可缓存。</summary>
    Unavailable,
}

/// <summary>
/// 生产者结果包装：旧生产者返回裸对象仍按 <see cref="Ok"/> 兼容；
/// <see cref="Authoritative"/> 为 false（Stale/Unavailable）时 GatherHub 不得写缓存。
/// </summary>
public readonly record struct GatherProduced(
    GatherValueState State,
    object? Value,
    bool Authoritative,
    string? Diagnostic = null)
{
    public static GatherProduced Ok(object? value)
        => new(GatherValueState.Ok, value, Authoritative: true);

    public static GatherProduced Empty(object? value = null, string? diagnostic = null)
        => new(GatherValueState.Empty, value, Authoritative: true, diagnostic);

    public static GatherProduced Unavailable(string? diagnostic = null)
        => new(GatherValueState.Unavailable, null, Authoritative: false, diagnostic);

    public static GatherProduced Stale(object? value, string? diagnostic = null)
        => new(GatherValueState.Ok, value, Authoritative: false, diagnostic);
}
