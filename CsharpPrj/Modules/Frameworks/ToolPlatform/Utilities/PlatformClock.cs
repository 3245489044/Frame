using System;
using System.Globalization;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// 通用时间戳生产点：UTC ISO-8601 固定形态（<c>+00:00</c>，InvariantCulture）。
/// <para>禁止各模块自行调用 DateTime(Offset).UtcNow 的 "o" 格式化（会产出 Z 后缀，与 UtcNow 偏移形态二源）。</para>
/// </summary>
public static class PlatformClock
{
    /// <summary>可注入时钟源（默认系统时钟）；测试与宿主可在装配期替换。</summary>
    public static TimeProvider Provider { get; set; } = TimeProvider.System;

    /// <summary>当前 UTC 时刻（用于租约/窗口比较等时间值计算）。</summary>
    public static DateTimeOffset NowUtc() => Provider.GetUtcNow();

    /// <summary>当前 UTC <see cref="DateTime"/>（用于记录中的非格式化时间值）。</summary>
    public static DateTime NowUtcDateTime() => Provider.GetUtcNow().UtcDateTime;

    /// <summary>当前 UTC 时间（ISO-8601 往返格式）。</summary>
    public static string NowIso() => ToIso(Provider.GetUtcNow());

    /// <summary>指定时刻转统一 ISO-8601 形态。</summary>
    public static string ToIso(DateTimeOffset value) => value.ToString("o", CultureInfo.InvariantCulture);

    /// <summary>可空时间转 ISO-8601（null 透传）。</summary>
    public static string? ToIso(DateTimeOffset? value) => value?.ToString("o", CultureInfo.InvariantCulture);

    /// <summary>解析 UTC/往返时间文本；assumeUniversal 用于无偏移历史文本按 UTC 解释。</summary>
    public static DateTimeOffset? ParseOrNull(string? text, bool assumeUniversal = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var styles = assumeUniversal
            ? DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal
            : DateTimeStyles.RoundtripKind;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, styles, out var parsed) ? parsed : null;
    }
}
