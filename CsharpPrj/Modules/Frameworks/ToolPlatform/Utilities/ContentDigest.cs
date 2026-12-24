using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// 内容摘要基元：SHA-256 全量 64 位小写 hex。
/// <para>各业务模块禁止自行 <c>SHA256.HashData + ToHexString</c>（SingleImplementation）。</para>
/// </summary>
public static class ContentDigest
{
    /// <summary>摘要前缀单源（键族与各摘要构造共用，禁各处手写字面量）。</summary>
    public const string Prefix = "sha256:";

    /// <summary>字符串内容指纹（UTF-8）。</summary>
    public static string Sha256Hex(string? text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty))).ToLowerInvariant();

    /// <summary>字节面内容指纹。</summary>
    public static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>文件内容指纹（流式读取，非 mtime）。</summary>
    public static string Sha256HexFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>带 <c>sha256:</c> 前缀的内容指纹（probe / attachment 口径唯一构造点）。</summary>
    public static string Sha256Prefixed(string? text)
        => Prefix + Sha256Hex(text);

    /// <summary>带 <c>sha256:</c> 前缀的字节面内容指纹。</summary>
    public static string Sha256Prefixed(byte[] bytes)
        => Prefix + Sha256Hex(bytes);

    /// <summary>带 <c>sha256:</c> 前缀的文件内容指纹（流式读取，非 mtime）。</summary>
    public static string Sha256PrefixedFile(string path)
        => Prefix + Sha256HexFile(path);

    /// <summary>
    /// 规范化摘要文本为 <c>sha256:hex</c>（缺前缀补前缀；可选统一小写）；不重算哈希。
    /// 摘要前缀规范的唯一实现（<see cref="RuntimeKeys.NormalizeSha256"/> 等一律委托本方法）。
    /// </summary>
    public static string NormalizePrefixed(string? value, bool lowercase = false)
    {
        var text = value ?? string.Empty;
        var body = text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? text[Prefix.Length..] : text;
        if (lowercase) body = body.ToLowerInvariant();
        return Prefix + body;
    }

    /// <summary>
    /// 版本化内容指纹：<c>{scope}-v{version}|{payload}</c> 的 SHA-256。
    /// 版本号来自常量（禁在调用点写 <c>"graph-v1"</c> 之类字面量，防常量/字面量双源漂移）。
    /// </summary>
    public static string VersionedSha256Hex(string scope, int version, string payload)
        => Sha256Hex($"{scope}-v{version.ToString(CultureInfo.InvariantCulture)}|{payload}");
}
