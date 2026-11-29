#nullable enable

namespace Common.PlaceholderFramework.Core;

/// <summary>级别序与结果级级别解析（唯一实现）。</summary>
public static class LogLevelPolicy
{
    private static readonly Dictionary<string, int> Ranks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TRACE"] = 0,
        ["DEBUG"] = 1,
        ["INFO"] = 2,
        ["WARN"] = 3,
        ["WARNING"] = 3,
        ["ERROR"] = 4,
        ["FATAL"] = 5,
    };

    /// <summary>级别名归一（未知级别按 Info，与 <c>LogFilterLoader</c> 同口径）。</summary>
    public static string Normalize(string? level)
    {
        if (string.IsNullOrWhiteSpace(level)) return "INFO";
        var normalized = level.Trim().ToUpperInvariant();
        return normalized == "WARNING" ? "WARN" : normalized;
    }

    /// <summary>级别序；未知按 Info。</summary>
    public static int Rank(string? level)
        => Ranks.TryGetValue(Normalize(level), out var rank) ? rank : 2;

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
            return ApplyRole(definition.Role, Normalize(rule.Level));
        }

        return ApplyRole(definition.Role, fallback);
    }

    /// <summary>
    /// 事实角色 → 级别的派生（运行期唯一收口点；静态侧判据 = Check-LogMessages 检查 12/17）。
    /// <para>fact.detail / debug：不得占用 Info（Info 只装一次运行/一批/一次启动的结论），
    /// 但保留 Warn/Error（失败明细必须可见）；fact.terminal / fact.summary：至少 Info；
    /// 未声明 role：按 Debug 处理（等价「未注册即降级」，不允许静默占用 Info）。</para>
    /// </summary>
    private static string ApplyRole(string? role, string level)
    {
        if (string.IsNullOrWhiteSpace(role)) return "DEBUG";

        switch (role)
        {
            case "fact.detail":
            case "debug":
                return Rank(level) == 2 ? "DEBUG" : level;
            case "fact.terminal":
            case "fact.summary":
                return Rank(level) < 2 ? "INFO" : level;
            default:
                return level;
        }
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
