using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.ToolPlatform;

public sealed record SubprocessResult(
    int ExitCode,
    bool TimedOut,
    string StandardOutput,
    string StandardError);

/// <summary>
/// 子进程执行唯一基元：重定向输出必须并发排空（否则子进程写满管道即死锁），超时杀进程树并返回截断输出。
/// </summary>
public static class SubprocessRunner
{
    public const int DefaultMaxCaptureChars = 65536;

    public static SubprocessResult Run(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        int timeoutMs,
        int maxCaptureChars = DefaultMaxCaptureChars,
        IReadOnlyDictionary<string, string?>? environment = null,
        CancellationToken ct = default,
        bool useUtf8 = false)
    {
        if (string.IsNullOrWhiteSpace(fileName)) throw new ArgumentException("fileName required", nameof(fileName));
        ct.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (useUtf8)
        {
            startInfo.StandardOutputEncoding = Encoding.UTF8;
            startInfo.StandardErrorEncoding = Encoding.UTF8;
        }
        if (environment is not null)
        {
            foreach (var pair in environment)
                startInfo.Environment[pair.Key] = pair.Value ?? string.Empty;
        }
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("process-start-failed:" + fileName);
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var cancelRegistration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* best-effort kill */ }
        });
        var waitMs = Math.Max(0, timeoutMs);
        var exited = process.WaitForExit(waitMs);
        var timedOut = !exited;
        if (timedOut)
        {
            try { process.Kill(entireProcessTree: true); }
            catch { /* best-effort kill */ }
            process.WaitForExit(2000);
        }
        try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 2000); }
        catch (AggregateException) { /* timeout/stream failures are reported via output truncation */ }
        var stdout = SafeResult(stdoutTask);
        var stderr = SafeResult(stderrTask);
        if (ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);
        return new SubprocessResult(
            timedOut ? -1 : process.ExitCode,
            timedOut,
            Bound(stdout, maxCaptureChars),
            Bound(stderr, maxCaptureChars));
    }

    private static string SafeResult(Task<string> task)
    {
        if (!task.IsCompleted) return string.Empty;
        try { return task.Result; }
        catch (AggregateException) { return string.Empty; }
    }

    private static string Bound(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (maxChars <= 0 || text!.Length <= maxChars) return text!;
        return text[..maxChars];
    }
}
