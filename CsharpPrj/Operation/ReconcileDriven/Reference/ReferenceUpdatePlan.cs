using System;
using System.Collections.Generic;

namespace Operation.ReconcileDriven.Reference;

/// <summary>
/// 更新计划中的一步（<b>Y 输出</b>）：<c>before → after</c> + 所需显式开关 + 理由。
/// <para>可逆性（A3）的载体就是本记录：before/after 都进账本，据此可回滚。</para>
/// </summary>
/// <param name="Id">引用身份（不变）。</param>
/// <param name="Change">变更型（只允许 C1/C2/C3）。</param>
/// <param name="Before">变更前值（旧 rel 或旧摘要）。</param>
/// <param name="After">变更后值（新 rel 或新摘要）。</param>
/// <param name="RequiresFlag">执行所需显式开关（如 <c>AutoRegister</c>）。</param>
/// <param name="Reason">结构理由（判据码 + 事实）。</param>
public sealed record ReferenceUpdateStep(
    ReferenceId Id,
    ReferenceChangeKind Change,
    string? Before,
    string? After,
    string? RequiresFlag,
    string Reason);

/// <summary>
/// 更新计划（<b>Y 输出</b>）：只含自动安全集（C1/C2/C3）。
/// <para>人工项（C4/C5/C5'）不进入本计划，由 manual 通道逐条输出（带 cite + excl）。</para>
/// </summary>
public sealed record ReferenceUpdatePlan(IReadOnlyList<ReferenceUpdateStep> Steps)
{
    /// <summary>空计划（无自动项）。</summary>
    public static readonly ReferenceUpdatePlan Empty = new(Array.Empty<ReferenceUpdateStep>());

    /// <summary>计划是否为空。</summary>
    public bool IsEmpty => Steps.Count == 0;
}
