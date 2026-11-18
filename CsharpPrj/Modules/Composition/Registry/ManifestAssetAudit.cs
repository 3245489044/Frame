using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Modules.Registry;

/// <summary>
/// 部署清单声明件缺失项（结构事实：清单 + 库 + 资产文件名）。
/// </summary>
public sealed class ManifestAssetMiss
{
    public string Manifest { get; init; } = "";

    public string Library { get; init; } = "";

    public string Asset { get; init; } = "";
}

/// <summary>
/// 「清单声明件 vs 实目录」审计结果。判据载体 = 清单结构与目录实文件，不含执行者叙述。
/// </summary>
public sealed class ManifestAssetAuditResult
{
    public static readonly ManifestAssetAuditResult Empty = new();

    public int ManifestCount { get; init; }

    public IReadOnlyList<ManifestAssetMiss> Missing { get; init; } = Array.Empty<ManifestAssetMiss>();

    public bool IsPartial => Missing.Count > 0;

    public string FormatTopMissing(int top)
        => Missing.Count == 0
            ? ""
            : string.Join(" | ", Missing.Take(top).Select(m => $"{m.Library}:{m.Asset}"));

    public string FormatSummary() => $"manifests={ManifestCount}, missingCount={Missing.Count}";
}

/// <summary>
/// 装载前置自检唯一实现（A-2 / D-6）：deps.json 的 <c>type=project</c> 库所声明的 <c>runtime</c> 资产
/// 必须在**清单自身目录**可达。单点：
/// 1）宿主装载阶段调用一次（失败先于函数库装载可见）；
/// 2）部署/接线钩子直接读 <see cref="LastAudit"/>（不再二次查找，消除同一事实两个判据）。
/// 包引用（type=package）不在此判：其可达性由 runtimeconfig / 共享框架保证，属另一事实域。
/// </summary>
public static class ManifestAssetAudit
{
    private static ManifestAssetAuditResult _last = ManifestAssetAuditResult.Empty;

    /// <summary>最近一次审计结果（同一事实单写者；消费方只读）。</summary>
    public static ManifestAssetAuditResult LastAudit => Volatile.Read(ref _last);

    /// <summary>对扩展装配清单集合执行审计并登记为 <see cref="LastAudit"/>。</summary>
    public static ManifestAssetAuditResult Audit(IEnumerable<string>? manifestPaths)
    {
        var missing = new List<ManifestAssetMiss>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manifestCount = 0;

        foreach (var path in (manifestPaths ?? Array.Empty<string>())
                     .Where(p => !string.IsNullOrWhiteSpace(p))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path))
                continue;

            manifestCount++;
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir))
                continue;

            try
            {
                AuditOne(path, dir, missing, seen);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // 清单不可解析/不可读 = 显式缺件事实，不静默压平（NoSilentOutlet）。
                Add(missing, seen, path, "(deps-json)", $"unreadable:{ex.GetType().Name}");
            }
        }

        var result = new ManifestAssetAuditResult { ManifestCount = manifestCount, Missing = missing };
        Volatile.Write(ref _last, result);
        return result;
    }

    private static void AuditOne(
        string manifestPath, string dir, List<ManifestAssetMiss> missing, HashSet<string> seen)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;

        if (!root.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object)
            return;
        if (!root.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Object)
            return;

        var projectLibs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lib in libraries.EnumerateObject())
        {
            if (lib.Value.ValueKind == JsonValueKind.Object
                && lib.Value.TryGetProperty("type", out var type)
                && type.ValueKind == JsonValueKind.String
                && string.Equals(type.GetString(), "project", StringComparison.OrdinalIgnoreCase))
            {
                projectLibs.Add(lib.Name);
            }
        }

        if (projectLibs.Count == 0)
            return;

        foreach (var target in targets.EnumerateObject())
        {
            if (target.Value.ValueKind != JsonValueKind.Object)
                continue;

            foreach (var lib in target.Value.EnumerateObject())
            {
                if (!projectLibs.Contains(lib.Name))
                    continue;
                if (!lib.Value.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (var asset in runtime.EnumerateObject())
                {
                    var fileName = Path.GetFileName(asset.Name.Replace('/', Path.DirectorySeparatorChar));
                    if (string.IsNullOrEmpty(fileName)
                        || !fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!File.Exists(Path.Combine(dir, fileName)))
                        Add(missing, seen, manifestPath, lib.Name, fileName);
                }
            }
        }
    }

    private static void Add(
        List<ManifestAssetMiss> missing, HashSet<string> seen, string manifest, string library, string asset)
    {
        if (!seen.Add($"{manifest}|{library}|{asset}"))
            return;

        missing.Add(new ManifestAssetMiss { Manifest = manifest, Library = library, Asset = asset });
    }
}
