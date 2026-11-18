using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace PathManager;

/// <summary>声明生成物的定位结果（结构事实：状态 + 路径 + 内容指纹 + 已搜候选）。</summary>
public enum DeclarationArtifactStatus
{
    /// <summary>唯一命中且可读。</summary>
    Found = 0,

    /// <summary>全部候选均不存在（不等于「不存在」；候选清单必须可见）。</summary>
    Missing = 1,

    /// <summary>命中多处且内容不一致（禁止任选其一）。</summary>
    Ambiguous = 2,

    /// <summary>入参或读取失败。</summary>
    Invalid = 3,
}

/// <summary>
/// 一次生成物定位的事实账：<see cref="Searched"/> 是失败诊断的唯一载体（候选回显），
/// 调用方不得自行拼「未找到」文案（禁静默）。
/// </summary>
public sealed record DeclarationArtifactLocation(
    DeclarationArtifactStatus Status,
    string? Path,
    string? Sha256,
    IReadOnlyList<string> Searched,
    string? Error)
{
    /// <summary>是否唯一命中。</summary>
    public bool IsFound => Status == DeclarationArtifactStatus.Found;

    /// <summary>稳定失败描述（Found 时为空串）。</summary>
    public string Describe()
        => IsFound ? string.Empty : Error ?? Status.ToString();
}

/// <summary>
/// 声明生成物定位（**唯一实现**）：把「生成物在哪」从各消费方自写的搜索根收敛为一处。
/// <para>
/// 根序（禁读 <see cref="Environment.CurrentDirectory"/>：工作目录由启动契约固定，不能成为隐性依赖）：
/// ① 显式路径（测试/探针）；② 主根（调用方声明的产品根）；③ <c>FILEDRIVEN_DECLARATION_ROOT</c>；
/// ④ 发布态 <see cref="RuntimeLayout.ConfigDir"/>/<c>Artifacts</c>；⑤ <c>AppContext.BaseDirectory</c>/config。
/// </para>
/// <para>
/// 多命中：内容指纹相同视为同一份（取首命中并保留候选账）；内容不同 ⇒ Ambiguous（不得猜）。
/// 定位器只做「找到/找不到/歧义」，不做业务降级；缺失由消费方按 fail-closed 处理。
/// </para>
/// </summary>
public static class DeclarationArtifactLocator
{
    /// <summary>生成物根覆盖（测试/探针/发布运维；优先级高于产品根）。</summary>
    public const string RootEnvironmentVariable = "FILEDRIVEN_DECLARATION_ROOT";

    /// <summary>发布态的生成物子目录（与人写声明源 <c>Config/DrivenConfig</c> 分离，避免双真值）。</summary>
    public const string PublishedSubdirectory = "Artifacts";

    /// <summary>按文件名定位生成物。</summary>
    public static DeclarationArtifactLocation Locate(
        string fileName,
        string? explicitPath = null,
        string? primaryRoot = null)
    {
        if (string.IsNullOrWhiteSpace(fileName) && string.IsNullOrWhiteSpace(explicitPath))
            return Invalid(Array.Empty<string>(), "生成物文件名为空");

        var searched = new List<string>();

        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            searched.Add(explicitPath!);
            return File.Exists(explicitPath)
                ? Load(explicitPath!, searched)
                : Missing(searched, "显式路径不存在：" + explicitPath);
        }

        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(primaryRoot)) roots.Add(primaryRoot!);

        var overridden = Environment.GetEnvironmentVariable(RootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overridden)) roots.Add(overridden!);

        try
        {
            if (RuntimeLayout.IsPublished)
                roots.Add(Path.Combine(RuntimeLayout.ConfigDir, PublishedSubdirectory));
        }
        catch
        {
            // 发布根探测失败不阻断开发态；候选账里仍能看到实际尝试过的根。
        }

        roots.Add(Path.Combine(AppContext.BaseDirectory, "config"));

        var hits = new List<string>(1);
        foreach (var root in roots)
        {
            var candidate = Path.Combine(root, fileName);
            searched.Add(candidate);
            if (File.Exists(candidate)) hits.Add(Path.GetFullPath(candidate));
        }

        if (hits.Count == 0) return Missing(searched, "未找到声明生成物 " + fileName);
        if (hits.Count == 1) return Load(hits[0], searched);

        var hashes = hits.Select(ComputeSha256).Distinct(StringComparer.Ordinal).ToArray();
        if (hashes.Length == 1) return new DeclarationArtifactLocation(
            DeclarationArtifactStatus.Found, hits[0], hashes[0], searched, null);

        return new DeclarationArtifactLocation(
            DeclarationArtifactStatus.Ambiguous,
            null,
            null,
            searched,
            "同一生成物命中多处且内容不同：" + string.Join("；", hits));
    }

    private static DeclarationArtifactLocation Load(string path, IReadOnlyList<string> searched)
    {
        try
        {
            return new DeclarationArtifactLocation(
                DeclarationArtifactStatus.Found, path, ComputeSha256(path), searched, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Invalid(searched, "生成物读取失败：" + ex.GetType().Name + ":" + ex.Message);
        }
    }

    private static DeclarationArtifactLocation Missing(IReadOnlyList<string> searched, string error)
        => new(DeclarationArtifactStatus.Missing, null, null, searched, error);

    private static DeclarationArtifactLocation Invalid(IReadOnlyList<string> searched, string error)
        => new(DeclarationArtifactStatus.Invalid, null, null, searched, error);

    private static string ComputeSha256(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
