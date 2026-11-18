#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Share.Conversation.Rendering.Surface;

namespace Share.Conversation.Rendering.Surface.Contract;

/// <summary>
/// 声明装载（**唯一读盘点 + 唯一解析器**）：`Config/ui/surface.generated.json` 只在这里读一次、解析一次。
/// <para>判据：<c>File.ReadAllText("...surface.generated.json")</c> 生产命中 = 1；
/// <c>SurfaceProgramDeclaration.Parse</c> 生产调用点 = 1（本类）。</para>
/// <para>指纹与调用方传入的已提交指纹不一致 ⇒ <see cref="SurfaceDeclarationLoadResult.Fail"/>，
/// 调用方必须把 <c>declaration-fingerprint-mismatch</c> 落成可见降级，禁静默使用旧档。</para>
/// </summary>
public static class SurfaceDeclarationLoader
{
    /// <summary>装载。</summary>
    /// <param name="declarationPath">生成物路径。</param>
    /// <param name="committedFingerprint">已提交指纹（空/null ⇒ 不校验，仅告警口径由调用方决定）。</param>
    public static SurfaceDeclarationLoadResult Load(string? declarationPath, string? committedFingerprint = null)
    {
        if (string.IsNullOrWhiteSpace(declarationPath)) return SurfaceDeclarationLoadResult.Fail("declaration-path-missing");
        if (!File.Exists(declarationPath)) return SurfaceDeclarationLoadResult.Fail("declaration-missing");

        string text;
        try
        {
            text = File.ReadAllText(declarationPath!);
        }
        catch (Exception ex)
        {
            return SurfaceDeclarationLoadResult.Fail("declaration-unreadable:" + ex.GetType().Name);
        }

        SurfaceDeclarationSnapshot snapshot;
        try
        {
            var program = SurfaceProgramDeclaration.Parse(text);
            snapshot = new SurfaceDeclarationSnapshot(
                program.Fingerprint,
                program.ActiveProfile,
                program.Settings,
                program.Profiles.Keys.ToArray())
            {
                Program = program,
            };
        }
        catch (JsonException ex)
        {
            return SurfaceDeclarationLoadResult.Fail("declaration-parse-error:" + ex.GetType().Name);
        }

        if (!snapshot.HasFingerprint) return SurfaceDeclarationLoadResult.Fail("declaration-fingerprint-missing", snapshot);
        if (!string.IsNullOrWhiteSpace(committedFingerprint)
            && !string.Equals(snapshot.Fingerprint, committedFingerprint, StringComparison.Ordinal))
        {
            return SurfaceDeclarationLoadResult.Fail("declaration-fingerprint-mismatch", snapshot);
        }

        return SurfaceDeclarationLoadResult.Ok(snapshot);
    }
}
