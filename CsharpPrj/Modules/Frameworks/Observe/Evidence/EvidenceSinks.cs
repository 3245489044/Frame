using System;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Modules.Observe.Evidence;

/// <summary>证据出口契约：报告期逐条转发，不在采集热路径调用。</summary>
public interface IEvidenceSink
{
    void Emit(in EvidenceRecord record);
}

/// <summary>
/// 证据输出：稳定 schema + 秒级时间戳 + 进程号落盘，避免并发/同秒覆盖。
/// <para>路径优先级：<c>ENGINE_EVIDENCE_DIR</c> → 仓库根 <c>Data\Tests\evidence</c> → 进程目录 <c>Evidence</c>
/// （project.md:Path.testDataRoot）。</para>
/// </summary>
public static class EvidenceSinks
{
    public const string Schema = "evidence-v1";

    // 字段名与 03 文档 §1.5 的 schema 对齐（schema/frame/windowFrames/sources/records 等 camelCase）；
    // C# 类型仍是 §2 的 PascalCase 记录，二者只在序列化边界转换。
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>把报告写成 JSON，返回落盘路径。</summary>
    public static string WriteJson(EvidenceReport report, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        string targetDir = directory ?? ResolveDirectory();
        Directory.CreateDirectory(targetDir);

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string fileName = $"evidence-{stamp}-{Environment.ProcessId}.json";
        string path = Path.Combine(targetDir, fileName);

        int suffix = 1;
        while (File.Exists(path))
            path = Path.Combine(targetDir, $"evidence-{stamp}-{Environment.ProcessId}-{suffix++}.json");

        File.WriteAllText(path, JsonSerializer.Serialize(report, JsonOptions));
        return path;
    }

    /// <summary>解析输出目录；与 <c>MetricSinks</c> 同一优先级形态。</summary>
    public static string ResolveDirectory()
    {
        var explicitDir = Environment.GetEnvironmentVariable("ENGINE_EVIDENCE_DIR");
        if (!string.IsNullOrWhiteSpace(explicitDir))
            return explicitDir;

        var repoRoot = FindRepoRoot(AppContext.BaseDirectory);
        if (repoRoot is not null)
            return Path.Combine(repoRoot, "Data", "Tests", "evidence");

        return Path.Combine(AppContext.BaseDirectory, "Evidence");
    }

    private static string? FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "Projects"))
                && Directory.Exists(Path.Combine(dir.FullName, "Frame", "CsharpPrj")))
                return dir.FullName;

            dir = dir.Parent;
        }

        return null;
    }
}
