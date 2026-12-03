using System;
using System.Collections.Generic;

namespace Common.Diagnostics
{
    /// <summary>
    /// 日志级别序（**唯一实现**，BCL-only）。
    /// <para>为什么下沉到 BasicMethod：<see cref="RawDeviceOutputChannel"/>（BasicMethod）与
    /// 占位符框架的 <c>LogLevelPolicy</c>（引用 BasicMethod）都必须有同一套级别序；
    /// 各处各写一份 switch 会让「WARN 是 3 还是 2」在两个出口上分叉（2026-12-03 实测两处实现）。</para>
    /// <para>未知/空级别按 Info（与 <c>LogFilterLoader</c> 同口径），由本类单点决定。</para>
    /// </summary>
    public static class LogLevels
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

        /// <summary>级别名归一（WARNING→WARN；空 ⇒ INFO）。</summary>
        public static string Normalize(string? level)
        {
            if (string.IsNullOrWhiteSpace(level)) return "INFO";
            var normalized = level.Trim().ToUpperInvariant();
            return normalized == "WARNING" ? "WARN" : normalized;
        }

        /// <summary>级别序；未知按 Info。</summary>
        public static int Rank(string? level)
            => Ranks.TryGetValue(Normalize(level), out var rank) ? rank : 2;
    }
}
