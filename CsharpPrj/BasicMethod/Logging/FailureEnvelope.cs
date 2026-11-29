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
