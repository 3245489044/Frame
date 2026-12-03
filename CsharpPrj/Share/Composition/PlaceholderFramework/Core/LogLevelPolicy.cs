#nullable enable

using Common.Diagnostics;

namespace Common.PlaceholderFramework.Core;

/// <summary>级别序与结果级级别解析（唯一实现；级别序本体在 <see cref="LogLevels"/>）。</summary>
public static class LogLevelPolicy
{
    /// <summary>级别名归一（未知级别按 Info，与 <c>LogFilterLoader</c> 同口径）。</summary>
    public static string Normalize(string? level) => LogLevels.Normalize(level);

    /// <summary>级别序；未知按 Info（单源 = <see cref="LogLevels.Rank"/>）。</summary>
    public static int Rank(string? level) => LogLevels.Rank(level);

    /// <summary>
    /// 解析一条消息的实际级别：按声明顺序首条命中；未命中回退词表 <see cref="LogMessageDef.Level"/>；
    /// 最后按 <see cref="LogMessageDef.Role"/> 收口（role 是级别的唯一来源，level 只是冗余声明）。
    /// <para>规则只读原始值面（字符串/布尔/数字/枚举/数组），不读正文文本。</para>
    /// </summary>
    public static string Resolve(LogMessageDef definition, IReadOnlyDictionary<string, object?>? raw)
    {
        var fallback = Normalize(definition.Level);

        if (raw is null || definition.LevelRules.Count == 0) return ApplyRole(definition.Role, fallback);

        foreach (var rule in definition.LevelRules)
        {
            if (string.IsNullOrWhiteSpace(rule.Field)) continue;
            if (!raw.TryGetValue(rule.Field, out var value)) continue;
            if (!Matches(rule, value)) continue;
            // 规则命中即「显式裁决」：只有 fact.terminal 保留不可降级的地板，
            // fact.summary 允许按声明规则降到 Debug（空拍/无变化），否则 O4 变化驱动对周期结论行永远不生效。
            return ApplyRoleForRule(definition.Role, Normalize(rule.Level));
        }

        return ApplyRole(definition.Role, fallback);
    }

    /// <summary>
    /// 事实角色 → 级别的派生（运行期唯一收口点；静态侧判据 = Check-LogMessages 检查 12/17）。
    /// <para><b>不再静默降级</b>：非法组合由 <see cref="ValidateDefinition"/> 在唯一发射出口拒绝并可见化，
    /// 本方法只负责「结论角色不低于 Info、未声明 role 按 Debug」的合法映射。
    /// 若在此把 fact.detail + Info 偷偷降为 Debug，调用方将永远看不到自己登记的错误（2026-11-30 实证）。</para>
    /// </summary>
    private static string ApplyRole(string? role, string level)
    {
        if (string.IsNullOrWhiteSpace(role)) return "DEBUG";

        return role switch
        {
            "fact.terminal" or "fact.summary" => Rank(level) < 2 ? "INFO" : level,
            // fact.detail / debug：级别即声明级别（合法性由 ValidateDefinition 前置拒绝，不做静默改写）。
            _ => level,
        };
    }

    /// <summary>
    /// 声明规则命中时的角色收口：只有 <c>fact.terminal</c> 保留「不低于 Info」的地板
    /// （结论行必须每次可见）；其余角色按规则给出的级别原样生效。
    /// <para>为什么不沿用 <see cref="ApplyRole"/>：那会把 <c>fact.summary</c> 的 Debug 规则抬回 Info，
    /// 于是「稳态/空拍降 Debug」在声明层写得出来、运行期永不生效（判据与行为矛盾）。</para>
    /// </summary>
    private static string ApplyRoleForRule(string? role, string level)
        => role == "fact.terminal" && Rank(level) < 2 ? "INFO" : level;

    /// <summary>
    /// 登记契约校验（**运行期唯一判据**，与静态门禁 Check-LogMessages 检查 12 同口径）：
    /// <c>fact.detail / debug</c> 不得声明 <c>Info</c>（Info 只装一次运行/一批/一次启动的结论），
    /// Warn/Error 属失败明细，必须保留可见，不在拒绝之列。
    /// <para>返回 false 时由调用方（HandlersService.Log）发一条可见 ERROR 并拒绝发射，
    /// 取代过去「静默降成 DEBUG、默认 Minimum=INFO 直接过滤」的不可见陷阱。</para>
    /// </summary>
    /// <param name="role">消息声明的角色（null/空 = 未声明，按既有 Debug 语义处理，不在此拒绝）。</param>
    /// <param name="level">消息声明的级别。</param>
    /// <param name="violation">不合法时的稳定原因码（空 = 合法）。</param>
    public static bool ValidateDefinition(string? role, string level, out string? violation)
    {
        violation = null;
        if (string.IsNullOrWhiteSpace(role)) return true;

        var rank = Rank(level);
        switch (role)
        {
            case "fact.detail":
            case "debug":
                // 只拒绝 Info（check12 原判据）；Warn/Error 是失败明细，必须保留可见，不在此拒绝。
                if (rank == 2)
                {
                    violation = "check12:" + role + "-info";
                    return false;
                }
                break;
            // fact.terminal / fact.summary 低于 Info 由 ApplyRole 提升为 Info，不构成登记违规。
        }

        return true;
    }

    /// <summary>
    /// 该消息可能产生的最高级别（供“参数构造前”的粗过滤使用）：
    /// 只要 levelRules 可能产生 Warn/Error，就不能按 Info 阈值提前短路。
    /// </summary>
    public static string MaxLevel(LogMessageDef definition)
    {
        var max = Normalize(definition.Level);
        foreach (var rule in definition.LevelRules)
        {
            if (Rank(rule.Level) > Rank(max)) max = Normalize(rule.Level);
        }
        return ApplyRole(definition.Role, max);
    }

    private static bool Matches(LogLevelRule rule, object? value)
    {
        var actual = ValueText(value);

        return rule.Op switch
        {
            "eq" => rule.Values.Count > 0 && string.Equals(actual, rule.Values[0], StringComparison.OrdinalIgnoreCase),
            "in" => rule.Values.Any(candidate => string.Equals(actual, candidate, StringComparison.OrdinalIgnoreCase)),
            "prefix" => rule.Values.Any(candidate =>
                actual.StartsWith(candidate, StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };
    }

    private static string ValueText(object? value)
    {
        if (value is null) return string.Empty;
        if (value is string text) return text;
        if (value is bool flag) return flag ? "true" : "false";
        if (value is IEnumerable<string> strings) return string.Join(",", strings);
        return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }
}
