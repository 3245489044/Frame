using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Modules.Frameworks.ToolCommand;

namespace Share.Frameworks.Process;

/// <summary>同步启动结果：退出码（超时映射 124）、stdout/stderr、是否超时。</summary>
public sealed record LauncherProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

/// <summary>detached 启动结果：子进程 pid 与日志落点。</summary>
public sealed record LauncherDetachedProcess(int Pid, string StdOutLog, string StdErrLog);

/// <summary>
/// Frame 通用启动器执行（第 2 类执行体）：按 <see cref="LaunchSpec"/> 启动承载进程；
/// 同步与 detached 共用同一启动规格，仅进程持有方式不同（等待退出 vs Start-Process 返回 pid）。
/// 不负责路径解析/环境变量拼装（由宿主按领域约定注入）。
/// </summary>
public static class LauncherProcess
{
    /// <summary>同步执行：等待承载进程退出（超时/取消经 <see cref="ProcessRunner"/> 杀整棵进程树）。</summary>
    public static async Task<LauncherProcessResult> RunAsync(LaunchSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var result = await ProcessRunner.RunAsync(new ProcessRunSpec
        {
            FileName = spec.FileName,
            Arguments = spec.Arguments,
            TimeoutMs = spec.TimeoutMs,
            Environment = spec.Environment,
        }, ct).ConfigureAwait(false);
        var exitCode = result.TimedOut ? 124 : result.ExitCode;
        return new LauncherProcessResult(exitCode, result.StandardOutput, result.StandardError, result.TimedOut);
    }

    /// <summary>
    /// 异步（detached）启动：通过短命 pwsh 执行 Start-Process 实现文件句柄重定向
    /// （父进程退出后子进程仍可写日志）；返回 pid 与日志落点。
    /// </summary>
    public static LauncherDetachedProcess StartDetached(
        LaunchSpec spec, string stdoutLog, string stderrLog, int waitTimeoutMs = 30_000)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var argumentList = string.Join(", ", spec.ArgumentList.Select(a => $"'{EscapeSingle(a)}'"));
        var startCommand =
            $"$p = Start-Process -FilePath '{EscapeSingle(spec.FileName)}' " +
            $"-ArgumentList @({argumentList}) " +
            $"-PassThru -WindowStyle Hidden -RedirectStandardOutput '{EscapeSingle(stdoutLog)}' -RedirectStandardError '{EscapeSingle(stderrLog)}'; " +
            "[Console]::Out.WriteLine($p.Id)";

        var result = ProcessRunner.RunAsync(new ProcessRunSpec
        {
            FileName = spec.FileName,
            Arguments = $"-NoProfile -Command \"{startCommand.Replace("\"", "\\\"")}\"",
            TimeoutMs = waitTimeoutMs,
            Environment = spec.Environment,
        }, CancellationToken.None).GetAwaiter().GetResult();

        var pid = 0;
        foreach (var line in (result.StandardOutput ?? string.Empty).Split('\n'))
        {
            if (int.TryParse(line.Trim(), out var parsed) && parsed > 0) { pid = parsed; break; }
        }
        if (result.ExitCode != 0 || pid <= 0)
        {
            throw new InvalidOperationException(
                $"detached 承载启动失败（exit={result.ExitCode}）：{OutputTail(result.StandardError ?? result.StandardOutput)}");
        }
        return new LauncherDetachedProcess(pid, stdoutLog, stderrLog);
    }

    /// <summary>输出尾部（对齐 PS Get-OutputTail：取最后 N 行）。</summary>
    public static string OutputTail(string? text, int lines = 8)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var all = text!.Replace("\r\n", "\n").Split('\n');
        var start = Math.Max(0, all.Length - Math.Max(1, lines));
        return string.Join("\n", all[start..]);
    }

    private static string EscapeSingle(string value) => value.Replace("'", "''");
}
