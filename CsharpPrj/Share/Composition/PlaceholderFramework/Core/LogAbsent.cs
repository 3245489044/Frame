#nullable enable

using System.Globalization;

namespace Common.PlaceholderFramework.Core;

/// <summary>
/// 「缺数据」在日志正文里的**唯一令牌**（<see cref="Token"/>）。
/// <para>为什么必须单源：缺值曾以 <c>absent</c> / <c>-</c> / 空串 / <c>n/a</c> / <c>0</c> 五种写法并存，
/// 于是「值为 0」与「值未知」在同一条行里不可区分（2026-11-14 实证：<c>frame=-</c>、
/// <c>configPath=</c>、<c>cardsBatched=n/a</c>、<c>presentRequests=3</c>）。本类把令牌文本声明一次，
/// 其余写法由 <see cref="Coerce"/> 在**绑定期**归一到本令牌，调用点不再各自发明写法。</para>
/// <para>与数值 0 的边界（本轮最要紧的一点）：<c>0</c> 是**测量值**，永不归一；未知只能由
/// <c>null</c> 或本令牌表达。<c>Of(long?)</c> / <c>Of(double?)</c> 是可空测量值的唯一投影。</para>
/// </summary>
public static class LogAbsent
{
    /// <summary>缺数据令牌：日志正文里唯一合法的「没有值」写法（可 grep、不与 0 混同）。</summary>
    public const string Token = "absent";

    /// <summary>
    /// 历史写法（封闭枚举）：全部归一为 <see cref="Token"/>。
    /// <para><c>null</c> 来自 <c>StringUtils.ConvertParameters</c> 对 JSON null 的输出；
    /// <c>-</c> 来自占位词 <c>UnknownTokens.Dash</c>；<c>n/a</c> 来自「未启用」分支。</para>
    /// </summary>
    private static readonly string[] LegacySpellings = { "-", "n/a", "null", "nil" };

    /// <summary>该值是否表示「没有值」（含空白串、令牌本身与全部历史写法）。</summary>
    public static bool IsAbsent(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;

        var trimmed = value.Trim();
        if (string.Equals(trimmed, Token, StringComparison.Ordinal)) return true;

        foreach (var legacy in LegacySpellings)
        {
            if (string.Equals(trimmed, legacy, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>把任意入参值归一成落盘文本：缺值 ⇒ <see cref="Token"/>，其余原样（<c>0</c> 保持 <c>0</c>）。</summary>
    public static string Coerce(string? value) => IsAbsent(value) ? Token : value!;

    /// <summary>可空整型测量值 → 文本（<c>null</c> ⇒ 令牌，<c>0</c> ⇒ <c>"0"</c>）。</summary>
    public static string Of(long? value)
        => value is { } known ? known.ToString(CultureInfo.InvariantCulture) : Token;

    /// <summary>可空浮点测量值 → 文本（<c>null</c> ⇒ 令牌，<c>0</c> ⇒ <c>"0"</c>）。</summary>
    public static string Of(double? value)
        => value is { } known ? known.ToString(CultureInfo.InvariantCulture) : Token;

    /// <summary>可空布尔事实 → 文本（<c>null</c> ⇒ 令牌；<c>false</c> 是事实，不得归一）。</summary>
    public static string Of(bool? value)
        => value is { } known ? (known ? "true" : "false") : Token;
}
