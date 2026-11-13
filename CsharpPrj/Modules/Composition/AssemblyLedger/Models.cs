#nullable enable

using System;
using System.Collections.Generic;
using System.Text;

namespace Modules.Composition.Assembly;

/// <summary>装配步骤结论（四态；跳过与成功必须可分，失败与致命必须可分）。</summary>
public enum AssemblyStepOutcome
{
    Success,
    Skipped,
    Failed,
    Aborted,
}

/// <summary>
/// 一条装配步骤的账本记录。位置参数是稳定读取面；<see cref="Reason"/> 只用于跳过，
/// <see cref="Error"/> 只用于失败。
/// </summary>
public sealed record AssemblyStepReport(
    string Name,
    AssemblyStepOutcome Outcome,
    long DurationMs,
    bool IsFatal,
    string? Reason = null,
    string? Error = null)
{
    public bool IsFailure => Outcome == AssemblyStepOutcome.Failed;

    public bool IsFatalFailure => IsFailure && IsFatal;

    public static AssemblyStepReport Success(string name, long durationMs, bool isFatal)
        => new(name, AssemblyStepOutcome.Success, durationMs, isFatal);

    public static AssemblyStepReport Skipped(string name, string reason, long durationMs, bool isFatal)
        => new(name, AssemblyStepOutcome.Skipped, durationMs, isFatal, reason);

    public static AssemblyStepReport Failed(string name, string error, long durationMs, bool isFatal)
        => new(name, AssemblyStepOutcome.Failed, durationMs, isFatal, null, error);

    public static AssemblyStepReport Aborted(string name, string? reason, long durationMs, bool isFatal)
        => new(name, AssemblyStepOutcome.Aborted, durationMs, isFatal, reason ?? "cancelled");

    public string ToRow(int index)
    {
        var sb = new StringBuilder();
        sb.Append("  step ").Append(index.ToString("00")).Append(' ').Append(Name)
          .Append(" outcome=").Append(Outcome)
          .Append(" fatal=").Append(IsFatal ? "true" : "false")
          .Append(" tookMs=").Append(DurationMs);
        if (Reason is not null) sb.Append(" reason=\"").Append(Reason).Append('"');
        if (Error is not null) sb.Append(" error=\"").Append(Error).Append('"');
        return sb.ToString();
    }
}

/// <summary>阶段清单条目：声明了哪些阶段、本次是否启用、未启用的原因。</summary>
public sealed record AssemblyStageDeclaration(
    string Stage,
    string Name,
    bool Enabled,
    string? SkipReason)
{
    public string ToRow()
        => $"  manifest {Stage} {Name} enabled={(Enabled ? "true" : "false")}"
           + (SkipReason is null ? string.Empty : $" reason=\"{SkipReason}\"");
}

/// <summary>一条装配步骤：名称 + 致命性 + 种类（不含执行体）。</summary>
public sealed record AssemblyStepDefinition<TKind>(string Name, bool IsFatal, TKind Kind);

/// <summary>
/// 装配计划：**顺序、致命性与种类的唯一声明面**。
/// <para>装配骨架按本表逐行登记（种类 → 执行体），因此不存在第二份「顺序/致命性/种类」清单。</para>
/// </summary>
public sealed class AssemblyPlan<TProfile, TKind>
    where TProfile : notnull
{
    private readonly IReadOnlyDictionary<TProfile, IReadOnlyList<AssemblyStepDefinition<TKind>>> _profiles;

    public AssemblyPlan(IReadOnlyDictionary<TProfile, IReadOnlyList<AssemblyStepDefinition<TKind>>> profiles)
        => _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));

    public IReadOnlyList<AssemblyStepDefinition<TKind>> For(TProfile profile)
        => _profiles.TryGetValue(profile, out var steps)
            ? steps
            : throw new ArgumentOutOfRangeException(nameof(profile), profile, "未登记的装配入口档。");
}
