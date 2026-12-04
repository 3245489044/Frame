#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Share.IdentityFramework;

/// <summary>指纹编码口径的注册名（DF6）：配置与实现必须同名，禁静默漂移。</summary>
public static class DeclarationFaceAlgorithmIds
{
    /// <summary><c>SHA256(join(ordinal)("path|sha256(content)"))</c>。</summary>
    public const string PathSha256V1 = "decl-face.path-sha256.v1";

    /// <summary><c>SHA256(concat(ordinal)("path|text\n"))</c>。</summary>
    public const string PathTextV1 = "decl-face.path-text.v1";

    /// <summary>已注册的算法 id（新增实现必须在此登记并过一致性向量）。</summary>
    public static IReadOnlyList<string> All { get; } = new[] { PathSha256V1, PathTextV1 };
}

/// <summary>
/// 声明域纯度策略（DF2）：运行角色永不参与指纹；运行根（<c>Data/</c>）文件不得登记为声明分节。
/// <para>角色词表不在此硬编码：由调用方注入。单源 = <c>Baselines\Declarations\DeclarationFaces.psd1</c>，
/// 与 <c>Data\Tests\declaration-face\vectors.json</c> 由测试对账（禁两份各写一套）。</para>
/// </summary>
public static class DeclarationFacePurity
{
    /// <summary>运行根前缀（仓库相对，统一 '/'）。</summary>
    public const string RuntimeDataRoot = "Data/";

    /// <summary>是否为运行角色。</summary>
    /// <param name="role">角色词。</param>
    /// <param name="runtimeRoles">运行角色集（注入）。</param>
    public static bool IsRuntimeRole(string role, IReadOnlyCollection<string> runtimeRoles)
        => runtimeRoles.Contains(role, StringComparer.Ordinal);

    /// <summary>路径是否落在运行根（<c>Data/</c>）下。</summary>
    /// <param name="repoRelativePath">仓库相对路径（'/' 或 '\' 均可）。</param>
    public static bool IsRuntimeDataPath(string repoRelativePath)
        => Normalize(repoRelativePath).StartsWith(RuntimeDataRoot, StringComparison.OrdinalIgnoreCase);

    /// <summary>声明面不变量检查；空清单 = 通过。</summary>
    /// <param name="face">待检声明面。</param>
    /// <param name="runtimeRoles">运行角色集（注入）。</param>
    public static IReadOnlyList<string> Violations(DeclarationFace face, IReadOnlyCollection<string> runtimeRoles)
    {
        ArgumentNullException.ThrowIfNull(face);
        ArgumentNullException.ThrowIfNull(runtimeRoles);

        var violations = new List<string>();
        if (string.IsNullOrWhiteSpace(face.FaceId)) { violations.Add("faceId 为空"); }
        if (string.IsNullOrWhiteSpace(face.EntryPath)) { violations.Add("entryPath 为空"); }
        if (!DeclarationFaceAlgorithmIds.All.Contains(face.AlgorithmId, StringComparer.Ordinal))
        {
            violations.Add($"algorithmId 未登记：{face.AlgorithmId}");
        }

        if (string.IsNullOrWhiteSpace(face.Fingerprint)) { violations.Add("fingerprint 为空"); }

        var previous = string.Empty;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in face.Sections ?? Array.Empty<DeclarationSection>())
        {
            var path = Normalize(section.Path);
            if (!string.Equals(path, section.Path, StringComparison.Ordinal))
            {
                violations.Add($"分节路径未归一（须 '/'）：{section.Path}");
            }

            if (!seen.Add(path)) { violations.Add($"分节路径重复：{path}"); }
            if (string.CompareOrdinal(previous, path) > 0) { violations.Add($"分节未按 path ordinal 升序：{previous} > {path}"); }
            previous = path;

            if (section.Optional && !section.Exists) { violations.Add($"optional 缺失分节进入了指纹：{path}"); }
            if ((section.Roles ?? Array.Empty<string>()).Any(role => IsRuntimeRole(role, runtimeRoles)))
            {
                violations.Add($"运行角色分节进入了声明面：{path}");
            }

            if (IsRuntimeDataPath(path))
            {
                violations.Add($"运行根文件登记为声明分节（ANTI-DECLARATION-IMPURITY）：{path}");
            }
        }

        foreach (var external in face.ExternalRefs ?? Array.Empty<DeclarationSection>())
        {
            if (!(external.Roles ?? Array.Empty<string>()).Any(role => IsRuntimeRole(role, runtimeRoles)))
            {
                violations.Add($"外部引用未声明运行角色：{external.Path}");
            }
        }

        return violations;
    }

    private static string Normalize(string? path) => (path ?? string.Empty).Replace('\\', '/');
}

/// <summary>
/// 声明面指纹复算（DF6 的两个注册口径）。与 PS（<c>UiBundleCompiler::Get-UiFingerprintFromPairs</c>）
/// 及 Usharp（<c>DeclarationArtifactFingerprint.Of</c>）共用同一组一致性向量。
/// </summary>
public static class DeclarationFaceCompose
{
    /// <summary>path-sha256 口径：entry|digest + (path|digest)，ordinal 排序后以 '\n' 连接取 SHA256。</summary>
    /// <param name="entryPath">入口路径。</param>
    /// <param name="entryDigest">入口摘要。</param>
    /// <param name="sections">已过滤的声明分节（运行角色/optional 缺失不在此列）。</param>
    public static string PathSha256(string entryPath, string entryDigest, IEnumerable<DeclarationSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);

        var lines = new List<string> { Pair(entryPath, entryDigest) };
        lines.AddRange(sections.Select(section => Pair(section.Path, section.Digest)));
        lines.Sort(StringComparer.Ordinal);
        return Sha256Hex(string.Join("\n", lines));
    }

    /// <summary>path-text 口径：<c>path|text</c> + '\n' 逐条拼接（ordinal 排序）后取 SHA256。</summary>
    /// <param name="sources">路径 → 文本 的源集。</param>
    public static string PathText(IEnumerable<KeyValuePair<string, string>> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var lines = sources
            .Select(pair => Pair(pair.Key, pair.Value))
            .OrderBy(line => line, StringComparer.Ordinal);
        return Sha256Hex(string.Concat(lines.Select(line => line + "\n")));
    }

    private static string Pair(string path, string value) => $"{Normalize(path)}|{value}";

    private static string Normalize(string? path) => (path ?? string.Empty).Replace('\\', '/');

    private static string Sha256Hex(string payload)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
}
