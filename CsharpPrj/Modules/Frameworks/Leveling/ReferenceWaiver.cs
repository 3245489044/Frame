#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Leveling;

/// <summary>
/// 按边反向依赖豁免（声明的一部分，可扫描/可计数/可报剩余额度）。
/// <para>
/// 正常路径用它，而不是全局 <see cref="LevelPolicy.AllowReverseDependency"/>：
/// 每条豁免必须指名 <see cref="RuleId"/>、引用方 <see cref="From"/>、被引用方 <see cref="To"/>、
/// 非空 <see cref="Reason"/> 与硬上限 <see cref="MaxUses"/>。
/// </para>
/// <para><see cref="From"/> / <see cref="To"/> 与级别规则同口径：无通配符 = 目录段前缀，含 <c>*</c>/<c>?</c> = 段 glob。</para>
/// </summary>
/// <param name="RuleId">豁免规则 id（出现在 <c>G-009</c> 违规里）。</param>
/// <param name="From">引用方路径（或目录/glob 模式）。</param>
/// <param name="To">被引用方路径（或目录/glob 模式）。</param>
/// <param name="Reason">豁免理由（必填；空 ⇒ 声明非法）。</param>
/// <param name="MaxUses">允许命中次数上限（≥1；用尽后恢复 <c>G-003</c>）。</param>
public sealed record ReferenceWaiver(
    string RuleId,
    string From,
    string To,
    string Reason,
    int MaxUses)
{
    /// <summary>不限次数（仍会逐条产出 <c>G-009</c> 并计数；不推荐）。</summary>
    public const int Unlimited = int.MaxValue;
}

/// <summary>单条豁免的消耗情况（报告用）。</summary>
public sealed record WaiverUsage(
    string RuleId,
    string From,
    string To,
    int Used,
    int MaxUses,
    int Remaining,
    bool Exhausted);

/// <summary>
/// 一次静态引用检查的报告：违规 + 豁免消耗 + 逃生阀使用次数。
/// <para>违规清单按严重度排序无关；<see cref="Violations"/> 中同时含 Error 与 Warning，
/// 调用方按 <see cref="LevelingSeverity.Error"/> 过滤阻断。</para>
/// </summary>
public sealed record ReferenceCheckReport(
    IReadOnlyList<LevelingViolation> Violations,
    IReadOnlyList<WaiverUsage> Waivers,
    int RemainingWaiverUses,
    int EscapeHatchUses)
{
    /// <summary>是否存在阻断级违规。</summary>
    public bool HasErrors
    {
        get
        {
            foreach (var violation in Violations)
            {
                if (violation.Severity == LevelingSeverity.Error)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
