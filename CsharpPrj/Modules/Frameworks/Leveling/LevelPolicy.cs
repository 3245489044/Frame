#nullable enable

using System;

namespace Modules.Leveling;

/// <summary>
/// 三个方向的许可策略（框架语义，不是声明数据）：引用方向 / 调用权限 / 状态资源触碰。
/// <para>
/// 默认（<see cref="Default"/>）是 **fail-closed**：反向依赖拒绝、跨级跳跃可见、未登记一律拒绝。
/// 反向依赖默认拒绝（核心级不得依赖其他级）；正常放行路径是按边豁免，
/// 全局 <see cref="AllowReverseDependency"/> 只作逃生阀且每条生效都留痕计数。
/// </para>
/// </summary>
public sealed class LevelPolicy
{
    /// <summary>默认策略：反向依赖拒绝，跨级跳跃告警，同级放行。</summary>
    public static LevelPolicy Default { get; } = new();

    /// <summary>
    /// **逃生阀**：是否允许反向依赖（默认 <c>false</c>）。
    /// <para>不得作为常规开关：一旦为 <c>true</c>，每条本应 <c>G-003</c> 的反向依赖都改记
    /// <c>G-010</c>（Warning）并计数，保证"有人打开了它"始终可见。</para>
    /// <para>按边、可计量的正常路径是声明里的 <c>waivers</c>（见 <see cref="ReferenceWaiver"/>）。</para>
    /// </summary>
    public bool AllowReverseDependency { get; init; }

    /// <summary>是否对"跳过中间级别"的合法方向引用产出告警（默认 <c>true</c>）。</summary>
    public bool FlagIntermediateSkip { get; init; } = true;

    /// <summary>
    /// 引用是否允许：<paramref name="from"/> 指向 <paramref name="to"/> 的静态依赖。
    /// <para>合法方向 = from.Rank ≤ to.Rank（低级别依赖高级别，如 other → core）；
    /// 高级别依赖低级别为反向，仅当显式开启或按边豁免。</para>
    /// </summary>
    public bool IsReferenceAllowed(Level from, Level to)
        => LevelFacts.Rank(from) <= LevelFacts.Rank(to) || AllowReverseDependency;

    /// <summary>调用是否允许：调用方秩必须 ≥ 被调用面要求秩。</summary>
    public bool IsCallAllowed(Level caller, Level required)
        => LevelFacts.Rank(caller) >= LevelFacts.Rank(required);

    /// <summary>状态/资源触碰是否允许：调用方秩必须 ≥ 资源要求的最低秩。</summary>
    public bool IsStateAccessAllowed(Level caller, Level minimum)
        => LevelFacts.Rank(caller) >= LevelFacts.Rank(minimum);

    /// <summary>合法方向的引用是否跨越了中间级别（other→core 跳过 semi-core）。</summary>
    public bool IsIntermediateSkip(Level from, Level to)
        => Math.Abs(LevelFacts.Rank(from) - LevelFacts.Rank(to)) > 1;
}
