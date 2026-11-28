using System;
using System.Collections.Generic;
using System.Text;
using Share.Composition.Text;

namespace Feature;

/// <summary>facet 复合键（单源）：<c>blockId/facetId</c>。</summary>
public static class FeatureKey
{
    /// <summary>分隔符（禁出现在 block/facet id 内）。</summary>
    public const char Separator = '/';

    /// <summary>组合 facet 键。</summary>
    public static string Of(string blockId, string facetId) => blockId + Separator + facetId;

    /// <summary>拆分 facet 键（无分隔符 ⇒ false）。</summary>
    public static bool TrySplit(string? key, out string blockId, out string facetId)
    {
        blockId = string.Empty;
        facetId = string.Empty;
        if (string.IsNullOrWhiteSpace(key)) return false;

        var index = key!.IndexOf(Separator);
        if (index <= 0 || index == key.Length - 1) return false;

        blockId = key[..index];
        facetId = key[(index + 1)..];
        return true;
    }
}

/// <summary>
/// 功能线格式与摘要（单源）：文档头 / 功能头 / facet 头 / 换行归一 / 内容指纹。
/// <para>纪律：头前缀只在本文件出现，Composer/Parser 共用；摘要委托 <see cref="TextDigest"/>（禁止第二份 SHA）。</para>
/// </summary>
public static class FeatureFormat
{
    /// <summary>文档头（第一行）。</summary>
    public const string DocumentHeader = "#!feature v1";

    /// <summary>
    /// 增量补丁头（第一行）：LLM/调用方**只输出变更部分**时的文档形态。
    /// <para>语义：未出现的块 = 未变；未出现的 facet = 未变。与整篇头互斥（同一解析入口按首行分派）。</para>
    /// </summary>
    public const string PatchDocumentHeader = "#!feature-patch v1";

    /// <summary>补丁头中基准摘要键（<c>| base=&lt;digest&gt;</c>；缺省 ⇒ 由调用方以期望摘要校验）。</summary>
    public const string BaseKey = "base";

    /// <summary>功能头前缀（行首）。</summary>
    public const string BlockHeader = "@@";

    /// <summary>文本 facet 头前缀（行首；仅当其后为声明过的 facet id 时才认作头）。</summary>
    public const string FacetHeader = "#@";

    /// <summary>合并指令前缀（行首；其后按 <c>into=</c> 键解析，容忍空白变体）。</summary>
    public const string MergeDirectivePrefix = "#!merge";

    /// <summary>合并目标键（<c>#!merge into=&lt;blockId&gt;</c>）。</summary>
    public const string MergeTargetKey = "into";

    /// <summary>新增块 id 前缀（占位 id；提交成功回填真实键）。</summary>
    public const string NewBlockPrefix = "new:";

    /// <summary>功能头/facet 头分隔符。</summary>
    public const char HeaderSeparator = '|';

    /// <summary>换行（LF 归一；禁 CRLF 混用）。</summary>
    public const char NewLine = '\n';

    /// <summary>摘要中「文本 ↔ 选择」的分隔（避免拼接碰撞）。</summary>
    public const char DigestSeparator = '\u001f';

    /// <summary>
    /// 解析块头（<c>@@ id | kind | label</c>）：**唯一实现**（解析器与草稿扫描共用）。
    /// <para>仅当行以 <c>@@ </c> 起首才认作块头；id 为空 ⇒ false（不伪造空身份）。</para>
    /// </summary>
    public static bool TryParseBlockHeader(
        string? line, out string blockId, out string kind, out string label)
    {
        blockId = string.Empty;
        kind = string.Empty;
        label = string.Empty;
        if (string.IsNullOrEmpty(line)) return false;

        var prefix = BlockHeader + " ";
        if (!line!.StartsWith(prefix, StringComparison.Ordinal)) return false;

        var body = line[prefix.Length..];
        var parts = body.Split(HeaderSeparator);
        blockId = parts.Length > 0 ? parts[0].Trim() : string.Empty;
        kind = parts.Length > 1 ? parts[1].Trim() : string.Empty;
        label = parts.Length > 2 ? parts[2].Trim() : string.Empty;
        return blockId.Length > 0;
    }

    /// <summary>规范化换行（CRLF/CR → LF）。</summary>
    public static string NormalizeNewlines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text!.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    /// <summary>纯文本内容指纹（摘要单源 = <see cref="TextDigest.Hash"/>）。</summary>
    public static string DigestOf(string? text) => TextDigest.Hash(text);

    /// <summary>文本 + 选择的内容指纹（选择键排序后参与，保证顺序无关）。</summary>
    public static string DigestOf(string? text, IReadOnlyDictionary<string, IReadOnlyList<string>>? selections)
    {
        var material = (text ?? string.Empty) + DigestSeparator + CanonicalSelections(selections);
        return DigestOf(material);
    }

    /// <summary>选择的规范形态（键排序、值去重排序、行以 LF 连接）。</summary>
    public static string CanonicalSelections(IReadOnlyDictionary<string, IReadOnlyList<string>>? selections)
    {
        if (selections is null || selections.Count == 0) return string.Empty;

        var keys = new List<string>(selections.Keys);
        keys.Sort(StringComparer.Ordinal);

        var sb = new StringBuilder();
        foreach (var key in keys)
        {
            if (sb.Length > 0) sb.Append(NewLine);
            sb.Append(key).Append('=').Append(string.Join(",", NormalizeKeys(selections[key])));
        }

        return sb.ToString();
    }

    /// <summary>键集规范形态：去空白、去重、序数排序。</summary>
    public static IReadOnlyList<string> NormalizeKeys(IReadOnlyList<string>? keys)
    {
        if (keys is null || keys.Count == 0) return Array.Empty<string>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>(keys.Count);
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            var normalized = key.Trim();
            if (seen.Add(normalized)) list.Add(normalized);
        }

        list.Sort(StringComparer.Ordinal);
        return list;
    }
}
