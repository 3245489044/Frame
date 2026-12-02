#nullable enable

using System;
using System.IO;
using System.Linq;
using Plate.JsonMethod.Utilities;
using Share.Conversation.Rendering.Surface;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 声明装载（**唯一读盘点 + 唯一信任判定点**）：<c>Config/ui/surface.generated.json</c> 只在这里读一次、严格解析一次。
/// <para>信任链两段：① 正文自哈希（<c>fingerprint</c>）证明「没被手改」；② 源输入摘要（<c>provenance</c>）
/// 证明「不是陈旧产物」。两者都通过才 <see cref="SurfaceDeclarationDisposition.Accepted"/>。</para>
/// <para>解析口径与生成器/门禁共用 <see cref="CanonicalJson"/>（严格 JSON；注释/尾随逗号不接受），
/// 因此「坏 JSON」不会再被误报成「缺指纹」。</para>
/// </summary>
public static class SurfaceDeclarationLoader
{
    /// <summary>装载。</summary>
    /// <param name="declarationPath">生成物路径。</param>
    /// <param name="committedFingerprint">已提交指纹（空/null ⇒ 不校验；外部信任锚，生产当前无产出方）。</param>
    public static SurfaceDeclarationLoadResult Load(string? declarationPath, string? committedFingerprint = null)
    {
        if (string.IsNullOrWhiteSpace(declarationPath))
        {
            return SurfaceDeclarationLoadResult.Fail(SurfaceDeclarationPolicy.CodePathMissing);
        }

        var fullPath = Path.GetFullPath(declarationPath!);
        if (!File.Exists(fullPath))
        {
            return SurfaceDeclarationLoadResult.Fail(SurfaceDeclarationPolicy.CodeMissing);
        }

        string text;
        try
        {
            text = File.ReadAllText(fullPath);
        }
        catch (Exception ex)
        {
            return SurfaceDeclarationLoadResult.Fail(
                SurfaceDeclarationPolicy.CodeUnreadable + ":" + ex.GetType().Name);
        }

        // 单次严格解析：canonical 正文 + 自哈希 + 根元素同源，杜绝「容错解析成功 / 严格复算失败」的原因码错位。
        var status = CanonicalJson.TryExtract(text, "fingerprint", out var body);
        switch (status)
        {
            case CanonicalJsonStatus.Unparseable:
                return SurfaceDeclarationLoadResult.Fail(SurfaceDeclarationPolicy.CodeParseError);
            case CanonicalJsonStatus.NotObject:
                return SurfaceDeclarationLoadResult.Fail(SurfaceDeclarationPolicy.CodeRootNotObject);
            case CanonicalJsonStatus.ExcludedKeyMissing:
                return SurfaceDeclarationLoadResult.Fail(SurfaceDeclarationPolicy.CodeFingerprintMissing);
        }

        var program = SurfaceProgramDeclaration.Parse(body.Root);
        var snapshot = new SurfaceDeclarationSnapshot(
            program.Fingerprint,
            program.ActiveProfile,
            program.Settings,
            program.Profiles.Keys.ToArray())
        {
            Program = program,
        };

        // ① 自洽：正文被手改而未重算 fingerprint ⇒ 拒绝。
        if (!string.Equals(body.Hash, body.DeclaredValue, StringComparison.Ordinal))
        {
            return SurfaceDeclarationLoadResult.Fail(SurfaceDeclarationPolicy.CodeFingerprintInconsistent, snapshot);
        }

        if (!string.IsNullOrWhiteSpace(committedFingerprint)
            && !string.Equals(body.DeclaredValue, committedFingerprint, StringComparison.Ordinal))
        {
            return SurfaceDeclarationLoadResult.Fail(SurfaceDeclarationPolicy.CodeFingerprintMismatch, snapshot);
        }

        // ② 新鲜：provenance 逐源复算（改了源但没重生成 ⇒ 陈旧）。
        var provenance = SurfaceDeclarationProvenance.Read(body.Root);
        if (provenance is null)
        {
            return SurfaceDeclarationLoadResult.Fail(SurfaceDeclarationPolicy.CodeProvenanceMissing, snapshot);
        }

        var freshness = provenance.Verify(ResolveSourceRoot(fullPath));
        if (freshness.Length > 0)
        {
            return SurfaceDeclarationLoadResult.Fail(freshness, snapshot);
        }

        return SurfaceDeclarationLoadResult.Ok(snapshot);
    }

    /// <summary>
    /// 源输入根（仓库根）：规范落点 <c>&lt;repo&gt;/Config/ui/surface.generated.json</c> ⇒ 取 <c>Config</c> 的父目录。
    /// 其它落点无法用产物内相对路径复算 ⇒ null（装载器按「源根未知」拒绝，不静默跳过）。
    /// </summary>
    /// <param name="declarationPath">生成物绝对路径。</param>
    internal static string? ResolveSourceRoot(string declarationPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(declarationPath));
        if (string.IsNullOrEmpty(directory)
            || !string.Equals(Path.GetFileName(directory), "ui", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var configDirectory = Path.GetDirectoryName(directory);
        if (string.IsNullOrEmpty(configDirectory)
            || !string.Equals(Path.GetFileName(configDirectory), "Config", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Path.GetDirectoryName(configDirectory);
    }
}
