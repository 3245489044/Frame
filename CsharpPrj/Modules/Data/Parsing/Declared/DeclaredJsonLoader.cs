#nullable enable

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Modules.Parsing.Declared;

/// <summary>
/// 声明文档快照（一次读盘的结构事实）：原文 + 内容指纹 + 根节点。
/// <para><see cref="Root"/> 是 <see cref="JsonElement.Clone"/> 产物，持有者可在解析文档释放后继续使用。</para>
/// </summary>
/// <param name="Path">规范路径（缓存键）。</param>
/// <param name="Text">原文（原文保留，供复算/诊断）。</param>
/// <param name="Fingerprint">正文 SHA256（小写十六进制）；运行期声明漂移判据。</param>
/// <param name="Root">根节点（克隆副本）。</param>
public sealed record DeclaredJsonDocument(string Path, string Text, string Fingerprint, JsonElement Root);

/// <summary>
/// 声明文件加载器（唯一实现）：path → {原文, 指纹, 根节点}，**同一路径只读盘一次**。
/// <para>零领域词、零宿主依赖；读盘委托可注入（单测用计数委托证明「读盘点 = 1」）。</para>
/// <para>缓存键 = 规范路径；<see cref="Clear"/> 仅测试/换档使用。</para>
/// </summary>
public static class DeclaredJsonLoader
{
    private static readonly ConcurrentDictionary<string, DeclaredJsonDocument> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly object Gate = new();

    /// <summary>
    /// 取声明文档；路径为空 / 文件缺失 / 读取委托返回 null ⇒ null（调用方给可见原因）。
    /// </summary>
    /// <param name="path">声明文件路径。</param>
    /// <param name="readText">读盘委托（缺省 = <see cref="File.ReadAllText(string)"/>；单测注入计数）。</param>
    public static DeclaredJsonDocument? TryLoad(string? path, Func<string, string?>? readText = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var full = Path.GetFullPath(path!);
        if (Cache.TryGetValue(full, out var cached)) return cached;

        lock (Gate)
        {
            if (Cache.TryGetValue(full, out cached)) return cached;

            var text = readText is null
                ? (File.Exists(full) ? File.ReadAllText(full) : null)
                : readText(full);
            if (text is null) return null;

            using var document = JsonDocument.Parse(text);
            var loaded = new DeclaredJsonDocument(
                full, text, FingerprintOf(text), document.RootElement.Clone());
            Cache[full] = loaded;
            return loaded;
        }
    }

    /// <summary>正文内容指纹（UTF-8 字节的 SHA256，小写十六进制）。</summary>
    public static string FingerprintOf(string? text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty))).ToLowerInvariant();

    /// <summary>清空缓存（测试/换档）。</summary>
    public static void Clear() => Cache.Clear();
}
