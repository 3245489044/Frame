#nullable enable

using System.Globalization;

namespace Common.Diagnostics;

/// <summary>
/// 失败信封（R6）：一次失败只允许**终裁层**写正文，其余层只写 <c>ref=failureId</c> + 自己的增量字段。
/// </summary>
/// <param name="FailureId">稳定失败标识（同一次失败的所有转述层共用）。</param>
/// <param name="Stage">失败发生阶段（脚本装载/命令行/交付门…）。</param>
/// <param name="RootCode">根因码（稳定受控词，非自由正文）。</param>
/// <param name="Message">根因原文（仅终裁层/证据层持有）。</param>
/// <param name="EvidenceRefs">证据引用（行号/证据文件/子 id）。</param>
public sealed record FailureEnvelope(
    string FailureId, string Stage, string RootCode, string Message, IReadOnlyList<string> EvidenceRefs);

/// <summary>
/// 失败标识的唯一派生实现：同一 (rootCode, seed) 必得同一 id（可 join、可反查）。
/// <para>不引入随机数/GUID：失败 id 必须能被下游按同一输入复算，否则「同一失败」无法归并。</para>
/// </summary>
public static class FailureIds
{
    /// <summary>FNV-1a 64 位（与仓库既有非加密指纹同族；只用于稳定标识，不做安全用途）。</summary>
    private const ulong OffsetBasis = 14695981039346656037UL;

    private const ulong Prime = 1099511628211UL;

    /// <summary>
    /// 派生失败 id：<c>{rootCode}-{8 位十六进制}</c>。
    /// </summary>
    /// <param name="rootCode">根因码（受控词；进入 id 便于人读/过滤）。</param>
    /// <param name="seed">失败种子（同一根因稳定的结构事实，如 action|rootKey）。</param>
    public static string Of(string rootCode, string seed)
    {
        var code = string.IsNullOrWhiteSpace(rootCode) ? "failure" : rootCode.Trim();
        var hash = OffsetBasis;
        foreach (var ch in code)
        {
            hash ^= ch;
            hash *= Prime;
        }

        hash ^= 0x1F; // 分隔符：避免 (a|bc) 与 (ab|c) 撞同一序列
        hash *= Prime;
        if (!string.IsNullOrEmpty(seed))
        {
            foreach (var ch in seed)
            {
                hash ^= ch;
                hash *= Prime;
            }
        }

        return code + "-" + (hash & 0xFFFFFFFFUL).ToString("x8", CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// 失败预览（L1 失败信封单源）的唯一截断实现：日志行只携带 ≤<c>maxChars</c> 的预览，
/// 全文归 <c>failureRefs</c> artifact，按 <c>failureId</c> 反查。
/// <para>与命令层 <c>LogTextTruncation</c> 分开：后者是「控件/返回值副本」预算（400），
/// 本类是失败信封预览预算（300），两者口径不再互相漂移。</para>
/// </summary>
public static class FailurePreview
{
    /// <summary>失败预览字符预算（含尾部省略号，返回值恒不超过该长度）。</summary>
    public const int DefaultMaxChars = 300;

    /// <summary>
    /// 生成单行预览：换行压成空格后截断，超出预算时以 <c>…</c> 收尾（长度恒 ≤ <paramref name="maxChars"/>）。
    /// </summary>
    public static string Of(string? text, int maxChars = DefaultMaxChars)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (maxChars <= 0) maxChars = DefaultMaxChars;

        var body = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (body.Length <= maxChars) return body;

        // 留一位给省略号：预览必须自带「后面还有全文」的可见信号，且总长不越预算。
        return body.Substring(0, maxChars - 1) + "…";
    }
}
