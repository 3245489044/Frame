#nullable enable

using System.Security.Cryptography;
using System.Text;

namespace Common.PlaceholderFramework.Core;

/// <summary>一次 artifact 外置的结果；<see cref="Reference"/> 是可直接放进日志正文的稳定引用。</summary>
public sealed record LogArtifact(string Reference, int Bytes, int Lines, string Fingerprint);

/// <summary>
/// 大对象/多行载荷的唯一外置出口。
/// <para>
/// 为什么必须外置：主日志是行式结构，JSON 被截断后既不能解析也不能阅读（2026-11-22 实证：
/// 2.5KB 自证行变成半截 JSON）。本类把完整内容落文件，主行只留
/// <c>artifactRef / bytes / lines / sha256</c>，证据不丢且主日志保持单行。
/// </para>
/// </summary>
public static class LogArtifactStore
{
    private static readonly object Sync = new();
    private static long _seq;

    /// <summary>artifact 根目录：优先 WF_DATA_ROOT，其次进程目录下 Logs/artifacts。</summary>
    public static string RootDirectory
    {
        get
        {
            var dataRoot = Environment.GetEnvironmentVariable("WF_DATA_ROOT");
            if (!string.IsNullOrWhiteSpace(dataRoot))
            {
                return Path.Combine(dataRoot, "Logs", "artifacts");
            }

            return Path.Combine(AppContext.BaseDirectory, "Logs", "artifacts");
        }
    }

    /// <summary>
    /// 尝试外置完整正文；失败返回 null（调用方必须显式降级，不得静默丢内容）。
    /// </summary>
    public static LogArtifact? TryWrite(string msgId, string content, string? traceId = null)
    {
        if (string.IsNullOrEmpty(content)) return null;

        try
        {
            var day = DateTime.Now.ToString("yyyyMMdd");
            var trace = Sanitize(string.IsNullOrWhiteSpace(traceId) ? "no-trace" : traceId!);
            var id = Interlocked.Increment(ref _seq);
            var name = $"{DateTime.Now:HHmmssfff}-{id:D6}-{Sanitize(msgId)}.log";
            var directory = Path.Combine(RootDirectory, day, trace);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, content, Encoding.UTF8);

            var bytes = Encoding.UTF8.GetByteCount(content);
            var lines = content.Count(static ch => ch == '\n') + 1;
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..8]
                .ToLowerInvariant();

            var relative = Path.GetRelativePath(AppContext.BaseDirectory, path).Replace('\\', '/');
            return new LogArtifact(relative, bytes, lines, fingerprint);
        }
        catch
        {
            return null;
        }
    }

    private static string Sanitize(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        }
        return builder.Length == 0 ? "artifact" : builder.ToString();
    }
}

/// <summary>
/// 失败信封的全文外置（L1 失败信封单源）：同一 <c>failureId</c> 的全文只落一次 artifact，
/// 日志行只携带预览；反查约定 = artifact 首行为 <c>failureId=&lt;id&gt;</c>。
/// </summary>
public static class FailureRefsArtifact
{
    private static readonly object Sync = new();

    private static readonly Dictionary<string, string> Refs = new(StringComparer.Ordinal);

    /// <summary>
    /// 写入失败全文（同一 id 只写一次）；返回 artifact 引用。
    /// <para>写失败返回 <c>unavailable</c> 且不缓存，允许后续同 id 重试；空 id/空正文返回 <c>absent</c>。</para>
    /// </summary>
    public static string WriteOnce(string failureId, string? fullText)
    {
        if (string.IsNullOrWhiteSpace(failureId)) return "absent";
        if (string.IsNullOrEmpty(fullText)) return "absent";

        lock (Sync)
        {
            if (Refs.TryGetValue(failureId, out var known)) return known;

            var artifact = LogArtifactStore.TryWrite(
                "failureRefs", $"failureId={failureId}\n{fullText}\n", failureId);
            if (artifact is null) return "unavailable";

            Refs[failureId] = artifact.Reference;
            return artifact.Reference;
        }
    }
}
