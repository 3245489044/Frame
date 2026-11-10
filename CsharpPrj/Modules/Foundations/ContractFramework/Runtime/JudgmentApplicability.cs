namespace ContractFramework.Runtime;

/// <summary>
/// 判据适用性（与三值裁决正交）。
/// <para><c>NotApplicable</c> **不是通过**：它表示「该判据对该主体不成立」，是否放行由调用方显式决定；
/// 与 <see cref="Abstractions.ContractVerdict.Bottom"/>（不可判定）语义不同，二者不得互相冒充。</para>
/// </summary>
public enum JudgmentApplicability
{
    /// <summary>判据对该主体适用（此时 <c>Verdict</c> 才有放行含义）。</summary>
    Applicable = 0,

    /// <summary>判据对该主体不适用（如控件类型不在该通道）。</summary>
    NotApplicable = 1,
}
