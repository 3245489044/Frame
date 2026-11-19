#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace ContractFramework.Diagnostics;

/// <summary>
/// 生效面断言（V5 最小形态）：**进程内加载的程序集**是否就是**磁盘上的产物**。
/// <para>为什么必须做：<c>MissingMethodException</c>（源码有方法、运行期找不到）与
/// <c>BAKE generation-mismatch</c> 是同一事实的两面 —— 判据缺位时只能靠人猜「是不是没生效」。
/// 本断言把它压成一条可判结论：加载副本与产物指纹相等 ⇒ Green；不等 ⇒ Red/Stale；
/// 同名单副本 &gt;1 ⇒ Red（ALC 双副本，任何「已修复」都不可归因）。</para>
/// <para>只产出裁决，不阻断任何流程（是否阻断由调用方读 <see cref="Verdict"/> 决定）。</para>
/// <para>crit:micro —— 判据载体 = 内容指纹（SHA256）+ 已加载副本集合，不含执行者叙述。</para>
/// </summary>
public static class EffectiveFace
{
    /// <summary>
    /// 断言 <paramref name="unit"/> 的生效面。
    /// </summary>
    /// <param name="unit">程序集简单名（如 <c>Agent.Launcher</c>）。</param>
    /// <param name="artifactPath">期望产物的绝对路径。</param>
    public static Verdict Verify(string unit, string artifactPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactPath);

        var loaded = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => string.Equals(a.GetName().Name, unit, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Location)
            .Where(location => !string.IsNullOrEmpty(location))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var counters = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["loadedCopies"] = loaded.Length,
        };

        if (loaded.Length == 0)
        {
            return Verdict.Unknown(
                "effective-face",
                "effective.loaded-assembly-missing",
                subject: unit,
                detail: "未在 AppDomain 中找到已加载副本（判据不可判定）",
                sourceId: nameof(EffectiveFace));
        }

        if (loaded.Length > 1)
        {
            return Verdict.Create(
                "effective-face",
                VerdictOutcome.Red,
                VerdictDecisive.Stale,
                counters,
                new[]
                {
                    new OutletRecord(
                        "effective.duplicate-copies",
                        stage: "load",
                        scope: "effective-face",
                        subject: unit,
                        detail: string.Join(" | ", loaded)),
                },
                sourceId: nameof(EffectiveFace));
        }

        if (!File.Exists(artifactPath))
        {
            return Verdict.Missing(
                "effective-face",
                "effective.artifact-missing",
                subject: unit,
                detail: artifactPath,
                counters: counters,
                sourceId: nameof(EffectiveFace));
        }

        var loadedHash = Sha256(loaded[0]);
        var artifactHash = Sha256(artifactPath);
        if (!string.Equals(loadedHash, artifactHash, StringComparison.Ordinal))
        {
            return Verdict.Create(
                "effective-face",
                VerdictOutcome.Red,
                VerdictDecisive.Stale,
                counters,
                new[]
                {
                    new OutletRecord(
                        "effective.face-stale",
                        stage: "load",
                        scope: "effective-face",
                        subject: unit,
                        detail: $"loaded={loaded[0]}#{Short(loadedHash)} artifact={artifactPath}#{Short(artifactHash)}"),
                },
                sourceId: nameof(EffectiveFace));
        }

        return Verdict.Green(
            "effective-face",
            counters,
            sourceId: nameof(EffectiveFace),
            sourceFingerprint: loadedHash);
    }

    /// <summary>文件内容指纹（SHA256，小写十六进制）。</summary>
    /// <param name="path">文件绝对路径。</param>
    public static string Sha256(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Short(string hash)
        => hash.Length <= 12 ? hash : hash[..12];
}
