#nullable enable

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Plate.JsonMethod.Utilities;

/// <summary>canonical 抽取状态（**判据载体**：坏 JSON / 根非对象 / 缺被排除键 各自可判，不再折叠成同一个原因）。</summary>
public enum CanonicalJsonStatus
{
    /// <summary>可规范化：正文与被排除键的值均已取出。</summary>
    Ok,

    /// <summary>空文本 / 非 JSON（严格解析失败）。</summary>
    Unparseable,

    /// <summary>JSON 合法但根不是对象。</summary>
    NotObject,

    /// <summary>根对象缺被排除键，或该键不是字符串。</summary>
    ExcludedKeyMissing,
}

/// <summary>
/// canonical 正文抽取结果。
/// <para><see cref="CanonicalText"/> = 根对象去掉 <c>excludedRootKey</c> 后的 <c>ToJsonString()</c>；
/// <see cref="Hash"/> = 该正文的 UTF-8 SHA256（小写 hex）；<see cref="Root"/> = 原样根元素（供强类型读取）。</para>
/// </summary>
/// <param name="CanonicalText">canonical 正文。</param>
/// <param name="Hash">canonical 正文哈希。</param>
/// <param name="DeclaredValue">被排除键的原声明值。</param>
/// <param name="Root">原样根元素（未做排除）。</param>
public readonly record struct CanonicalJsonBody(
    string CanonicalText,
    string Hash,
    string DeclaredValue,
    JsonElement Root);

/// <summary>
/// canonical JSON 的**单一实现**（生成器 / 运行期装载器 / 门禁共用）：
/// 严格解析（注释与尾随逗号不接受）→ 去掉根级自哈希键 → 默认 <c>ToJsonString()</c> → UTF-8 SHA256 小写 hex。
/// <para>禁任何消费方私拷这套口径；需要「产物是否被手改」「源输入清单摘要」一律经本类。</para>
/// </summary>
public static class CanonicalJson
{
    /// <summary>哈希算法标识（写进产物的 provenance.algorithm）。</summary>
    public const string Algorithm = "sha256";

    /// <summary>
    /// 严格解析并抽取 canonical 正文与自哈希。
    /// </summary>
    /// <param name="text">JSON 原文。</param>
    /// <param name="excludedRootKey">根级被排除键（如 <c>fingerprint</c>）。</param>
    /// <param name="body">成功时的抽取结果。</param>
    public static CanonicalJsonStatus TryExtract(string? text, string excludedRootKey, out CanonicalJsonBody body)
    {
        body = default;
        if (string.IsNullOrWhiteSpace(text)) return CanonicalJsonStatus.Unparseable;

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return CanonicalJsonStatus.Unparseable;
        }

        if (node is not JsonObject root) return CanonicalJsonStatus.NotObject;

        if (!root.TryGetPropertyValue(excludedRootKey, out var declaredNode)
            || declaredNode is null
            || declaredNode.GetValueKind() != JsonValueKind.String)
        {
            return CanonicalJsonStatus.ExcludedKeyMissing;
        }

        var declared = declaredNode.GetValue<string>();
        var copy = root.DeepClone().AsObject();
        copy.Remove(excludedRootKey);
        var canonical = copy.ToJsonString();

        body = new CanonicalJsonBody(
            canonical,
            HashUtf8(canonical),
            declared,
            JsonSerializer.SerializeToElement(root));
        return CanonicalJsonStatus.Ok;
    }

    /// <summary>UTF-8 文本 → SHA256 小写 hex（文件内容摘要与 canonical 正文摘要同一口径）。</summary>
    /// <param name="text">文本。</param>
    public static string HashUtf8(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>JSON 节点 → canonical 序列化 → 哈希（生成器对「不含自哈希的正文」用）。</summary>
    /// <param name="node">正文根。</param>
    public static string HashOf(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return HashUtf8(node.ToJsonString());
    }

    /// <summary>
    /// 输入清单摘要：按路径序拼 <c>path|sha256\n</c> 后取 SHA256（provenance 聚合摘要的单一实现）。
    /// </summary>
    /// <param name="entries">路径 → 内容摘要。</param>
    public static string HashOfManifest(IEnumerable<KeyValuePair<string, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var buffer = new StringBuilder();
        foreach (var entry in entries.OrderBy(static e => e.Key, StringComparer.Ordinal))
        {
            buffer.Append(entry.Key).Append('|').Append(entry.Value).Append('\n');
        }

        return HashUtf8(buffer.ToString());
    }
}
