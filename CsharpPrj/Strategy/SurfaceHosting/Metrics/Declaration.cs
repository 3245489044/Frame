#nullable enable

namespace Strategy.SurfaceHosting.Metrics;

/// <summary>
/// 字段的**声明力**（这个数能证明什么）：只用于诊断读数，不构成任何放行依据
/// （<c>AX.MacroMicroSeparation</c>）。
/// </summary>
public enum ClaimScope
{
    /// <summary>接线：只证明回调/端口已挂上，不证明跑过。</summary>
    Wiring = 0,

    /// <summary>实跑：证明本进程/本窗口确实执行并计数。</summary>
    Executed = 1,

    /// <summary>正交事实：与渲染正确性无关的独立事实（身份/装配结果），不得当效果判据。</summary>
    OrthogonalFact = 2,
}

/// <summary>
/// 一条健康明细的声明：名称 + 取值 + 声明力。
/// <para>健康明细与 claim-scope 必须由**同一张声明表**生成（禁止两份键表手工同步）：
/// 表条目数 = 字段数 = claim-scope 条目数，可对账。</para>
/// </summary>
/// <param name="Name">字段名（health 快照的键）。</param>
/// <param name="Value">取值（缺值必须是占位词单源，不得用 -1/0 冒充）。</param>
/// <param name="Claim">声明力。</param>
public readonly record struct Declaration(string Name, object? Value, ClaimScope Claim);
