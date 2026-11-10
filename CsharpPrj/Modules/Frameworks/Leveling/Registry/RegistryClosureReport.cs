#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Leveling.Registry;

/// <summary>单载体结果（供诊断按载体聚合，而不是给人读的“通过 N 项”）。</summary>
/// <param name="CarrierId">载体 id。</param>
/// <param name="RequiredCount">必需集大小。</param>
/// <param name="ActualCount">实际集大小。</param>
/// <param name="GapCount">缺口数（<c>R-001</c>）。</param>
/// <param name="OrphanCount">多余数（<c>R-002</c>）。</param>
/// <param name="Violations">该载体的违规（含范围、重复、豁免）。</param>
public sealed record RegistryCarrierReport(
    string CarrierId,
    int RequiredCount,
    int ActualCount,
    int GapCount,
    int OrphanCount,
    IReadOnlyList<LevelingViolation> Violations);

/// <summary>
/// 闭合报告：<see cref="IsClosed"/> 为真只代表"在已声明的范围内没有缺口"，
/// 不代表"范围没被改小"——后者要看 <see cref="Warnings"/> 里有没有 <c>R-005</c>。
/// </summary>
/// <param name="Schema">声明 schema。</param>
/// <param name="Carriers">逐载体结果。</param>
/// <param name="Violations">全部违规（已按载体分组顺序拼接）。</param>
/// <param name="Waivers">豁免用量（逐条，含理由与剩余次数）。</param>
public sealed record RegistryClosureReport(
    string Schema,
    IReadOnlyList<RegistryCarrierReport> Carriers,
    IReadOnlyList<LevelingViolation> Violations,
    IReadOnlyList<WaiverUsage> Waivers)
{
    /// <summary>是否存在 Error（可拦截）。</summary>
    public bool IsClosed => Errors.Count == 0;

    /// <summary>Error 级违规。</summary>
    public IReadOnlyList<LevelingViolation> Errors
        => Violations.Where(v => v.Severity == LevelingSeverity.Error).ToArray();

    /// <summary>Warning 级违规。</summary>
    public IReadOnlyList<LevelingViolation> Warnings
        => Violations.Where(v => v.Severity == LevelingSeverity.Warning).ToArray();

    /// <summary>缺口（<c>R-001</c>，含 file:line 与载体）。</summary>
    public IReadOnlyList<LevelingViolation> Gaps
        => Violations.Where(v => v.Code == LevelingCodes.RegistryGap).ToArray();

    /// <summary>无见证范围数（<c>R-005</c>）：这些范围被移动/缩小后不可见。</summary>
    public int UnwitnessedScopeCount
        => Violations.Count(v => v.Code == LevelingCodes.RegistryScopeUnwitnessed);

    /// <summary>可直接写入日志/门禁输出的汇总行（可复算事实，不含叙述）。</summary>
    public string Summary
    {
        get
        {
            var carriers = string.Join(", ", Carriers.Select(c => $"{c.CarrierId}:{c.GapCount}缺/{c.OrphanCount}余"));
            var waiverUses = Waivers.Where(w => w.Used > 0).Sum(w => w.Used);
            return $"registry-closure schema={Schema} carriers={Carriers.Count} errors={Errors.Count} warnings={Warnings.Count} gaps={Gaps.Count} waiverUses={waiverUses} [{carriers}]";
        }
    }

    /// <summary>门禁用：有 Error 即抛 <see cref="LevelingViolationException"/>（携带全部违规，一次呈现）。</summary>
    public void ThrowIfOpen()
    {
        var errors = Errors;
        if (errors.Count > 0)
        {
            throw new LevelingViolationException(errors);
        }
    }
}
