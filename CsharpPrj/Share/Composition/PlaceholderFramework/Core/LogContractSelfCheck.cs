using System;
using System.Linq;
using System.Text;
using Common.Diagnostics;

namespace Common.PlaceholderFramework.Core;

/// <summary>
/// 日志契约的**可失败判据入口**（2026-11-30：此前 <see cref="LogContractViolations.AssertClean"/>
/// 只有定义、零调用点，14 个违约键全程不影响启动/退出码）。
/// <para>
/// 语义分两档，由环境变量 <c>WF_LOG_CONTRACT_STRICT=1|true</c> 决定：
/// </para>
/// <list type="bullet">
/// <item>默认（非 strict）：输出一条可枚举的自检行（verdict=Green/Warn），不改变运行结论；</item>
/// <item>strict：在自检行之后再调 <see cref="LogContractViolations.AssertClean"/> —— 有违例即抛，
/// 供验收脚本/CI 把「日志不可信」判红。</item>
/// </list>
/// <para>
/// 为什么放在脚本收尾而不是启动：启动时词表/绑定违例尚未发生（本次运行 14 键全部出现在启动后 6–24 秒），
/// 启动自检只能看到空账，等于又造一个「看起来通过」的假绿。
/// </para>
/// </summary>
public static class LogContractSelfCheck
{
    public const string StrictEnvVar = "WF_LOG_CONTRACT_STRICT";

    /// <summary>selfcheck 单条日志的最终字符硬上限；完整明细仍由 Snapshot/AssertClean 持有。</summary>
    public const int MaxMessageChars = 1200;

    /// <summary>是否把违例升级为失败判据（默认关，避免把存量欠账直接变成启动崩溃）。</summary>
    public static bool StrictEnabled
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable(StrictEnvVar);
            if (string.IsNullOrWhiteSpace(raw)) return false;
            return string.Equals(raw, "1", StringComparison.Ordinal)
                   || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 输出契约自检（唯一调用点：脚本收尾 Converge）。返回当前违例键数。
    /// </summary>
    public static int Emit(string context)
    {
        var rows = LogContractViolations.Snapshot();
        var strict = StrictEnabled;
        var verdict = rows.Count == 0 ? "Green" : (strict ? "Red" : "Warn");
        var detail = Describe(rows);

        var headline = $"[{LogContractViolations.Marker}] selfcheck: verdict={verdict}, "
            + $"keys={rows.Count}, occurrences={LogContractViolations.Total}, strict={strict}";
        var diagnostic = $"context={context}, vocabularyMtime={LogVocabularyFacts.LatestMtimeUtc:O}, "
            + $"binary=[{DescribeEntryBinary()}], skew={DescribeSkew()}, detail=[{detail}]";
        var message = headline + ", " + diagnostic;
        message = BoundFinalMessage(message, headline);

        LogRepository.Write(
            rows.Count == 0 ? "INFO" : "WARN",
            "System",
            "LogContract",
            message,
            msgId: null,
            collapseKey: $"{LogContractViolations.Marker}|selfcheck");

        if (strict && rows.Count > 0)
        {
            LogContractViolations.AssertClean($"LogContractSelfCheck:{context}");
        }

        return rows.Count;
    }

    /// <summary>
    /// 入口程序集来源（文件 + mtime）：与 vocabulary 的 mtime 并排，即可在同一条日志里判定
    /// 「旧二进制 + 新词表」这类漂移，而不用去翻文件系统。
    /// </summary>
    /// <summary>
    /// 词表与入口程序集的先后关系：<c>binary-older-than-vocabulary</c> 即「旧二进制 + 新词表」，
    /// 本次失败现场（PlaceholderUnbound=verdictRef）正是该形态。仅作为可见事实，不改变 verdict。
    /// </summary>
    private static string DescribeSkew()
    {
        var vocabulary = LogVocabularyFacts.LatestMtimeUtc;
        var binary = EntryBinaryMtimeUtc();
        if (vocabulary == DateTime.MinValue || binary == DateTime.MinValue) return "unknown";
        return binary < vocabulary ? "binary-older-than-vocabulary" : "aligned-or-newer";
    }

    private static DateTime EntryBinaryMtimeUtc()
    {
        try
        {
            var location = System.Reflection.Assembly.GetEntryAssembly()?.Location;
            return string.IsNullOrWhiteSpace(location) ? DateTime.MinValue : System.IO.File.GetLastWriteTimeUtc(location);
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    private static string DescribeEntryBinary()
    {
        try
        {
            var location = System.Reflection.Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrWhiteSpace(location)) return "absent";
            var mtime = System.IO.File.GetLastWriteTimeUtc(location);
            return $"file={System.IO.Path.GetFileName(location)}, mtimeUtc={mtime:yyyy-MM-ddTHH:mm:ssZ}";
        }
        catch
        {
            return "unavailable";
        }
    }

    private static string BoundFinalMessage(string message, string headline)
    {
        if (message.Length <= MaxMessageChars) return message;

        const string note = " …[truncated; snapshot=full; use AssertClean snapshot]";
        var diagnosticBudget = Math.Max(0, MaxMessageChars - headline.Length - note.Length - 2);
        if (diagnosticBudget == 0)
            return headline.Length + note.Length <= MaxMessageChars
                ? headline + note
                : headline[..Math.Max(0, MaxMessageChars - note.Length)] + note;

        var separator = diagnosticBudget > 0 ? ", " : string.Empty;
        var keep = Math.Max(0, diagnosticBudget - separator.Length);
        return headline + separator + message[(headline.Length + 2)..(headline.Length + 2 + keep)] + note;
    }

    private static string Describe(System.Collections.Generic.IReadOnlyList<LogContractViolation> rows)
    {
        if (rows.Count == 0) return "clean";
        var builder = new StringBuilder();
        foreach (var row in rows)
        {
            builder.Append(row.Kind).Append(':').Append(row.MsgId);
            if (row.Unbound.Count > 0) builder.Append(" unbound=").Append(string.Join("/", row.Unbound));
            if (row.Unused.Count > 0) builder.Append(" unused=").Append(string.Join("/", row.Unused));
            builder.Append(" x").Append(row.Occurrences).Append("; ");
        }
        var text = builder.ToString().TrimEnd(' ', ';');
        // 自检行总预算的一部分：只保留前若干定位键，完整逐键信息由 AssertClean 异常/违例快照承载。
        const int MaxChars = 800;
        return text.Length <= MaxChars ? text : text.Substring(0, MaxChars) + $"…[truncated chars={text.Length}; use AssertClean snapshot]";
    }
}
