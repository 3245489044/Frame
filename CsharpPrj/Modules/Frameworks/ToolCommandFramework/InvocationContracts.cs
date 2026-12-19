using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.ToolCommand;

/// <summary>
/// 调用框架通用状态词域（与 Agent 运行态词域同值；单源在此，Agent 侧词表引用本类常量）。
/// 终态口径分列：核心终态（不含 partial）与含 partial 的终态（部分输出可交付），调用方按场景择一。
/// </summary>
public static class InvocationStates
{
    public const string Accepted = "accepted";
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Canceled = "canceled";
    public const string Partial = "partial";
    public const string Orphaned = "orphaned";

    /// <summary>核心终态（succeeded / failed / canceled / orphaned）；不含 partial。</summary>
    public static bool IsTerminal(string? state)
        => state is Succeeded or Failed or Canceled or Orphaned;

    /// <summary>含 partial 的终态口径（部分输出视作可收敛）。</summary>
    public static bool IsTerminalIncludingPartial(string? state)
        => IsTerminal(state) || state == Partial;
}

/// <summary>调用错误码（通用错误模型；业务细节由宿主在 Agent 侧映射，禁止各入口另造只在本入口生效的码）。</summary>
public static class InvocationErrorCodes
{
    public const string InvalidRequest = "invalid_request";
    public const string NotFound = "not_found";
    public const string Conflict = "conflict";
    public const string LauncherFailed = "launcher_failed";
    public const string LauncherNoRunData = "launcher_no_run_data";
    public const string Timeout = "timeout";
    public const string Canceled = "canceled";
    public const string BackendFailed = "backend_failed";
    public const string InternalError = "internal_error";
}

/// <summary>进程退出码（单源；宿主退出码常量引用本类，禁各入口另写数值）。</summary>
public static class InvocationExitCodes
{
    public const int Success = 0;
    public const int Timeout = 2;
    public const int RunFailed = 3;
    public const int InvalidRequest = 4;
    public const int BackendUnavailable = 5;
    public const int Conflict = 6;
    public const int GateFailed = 7;
    public const int StoreInconsistent = 8;
    public const int CoverageInsufficient = 9;
}

/// <summary>一次调用的启动规格：可执行程序、参数表、环境与超时（同步/detached 共用，仅进程持有方式不同）。</summary>
public sealed record LaunchSpec(
    string FileName,
    string Arguments,
    IReadOnlyList<string> ArgumentList,
    IReadOnlyDictionary<string, string> Environment,
    int TimeoutMs);

/// <summary>
/// 启动参数唯一构造器（纯函数，无 IO/无时钟）：请求文件经显式有值命名参数 <c>-RequestFile</c> 传递。
/// 禁止 <c>-Headless "&lt;path&gt;"</c> 形态——<c>-Headless</c> 是无值 switch，其后路径会落到位置参数（被当测试脚本执行）。
/// </summary>
public static class LaunchSpecBuilder
{
    public const int IdleBoundExtraSec = 60;
    public const int CommandTimeoutExtraSec = 30;

    public static LaunchSpec Build(
        string pwshPath,
        string launcherPath,
        string requestFile,
        int timeoutSec,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var argumentList = new List<string>
        {
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            launcherPath,
            "-Headless",
            "-RequestFile",
            requestFile,
        };
        // 单源派生：Arguments 由同一 ArgumentList 生成，避免两份参数表漂移。
        var arguments = string.Join(" ", argumentList.Select(QuoteIfNeeded));
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (environment is not null)
        {
            foreach (var pair in environment) env[pair.Key] = pair.Value;
        }
        return new LaunchSpec(pwshPath, arguments, argumentList, env, (timeoutSec + IdleBoundExtraSec) * 1000);
    }

    private static string QuoteIfNeeded(string argument)
        => argument.StartsWith("-", StringComparison.Ordinal)
            ? argument
            : $"\"{argument.Replace("\"", "\\\"")}\"";
}

/// <summary>统一请求信封（invocation-v1）的 schema 标识（公共字段白名单见 <see cref="InvocationEnvelopeFields"/>）。</summary>
public static class InvocationSchema
{
    public const string RequestEnvelopeV1 = "invocation-v1";
}

/// <summary>invocation-v1 顶层字段白名单（未知字段默认拒绝，避免静默拼写错误；扩展走 extensions）。</summary>
public static class InvocationEnvelopeFields
{
    public const string Schema = "schema";
    public const string Kind = "kind";
    public const string Profile = "profile";
    public const string Prompt = "prompt";
    public const string Attachments = "attachments";
    public const string Context = "context";
    public const string Execution = "execution";
    public const string Output = "output";
    public const string IdempotencyKey = "idempotencyKey";
    public const string Extensions = "extensions";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Schema, Kind, Profile, Prompt, Attachments, Context, Execution, Output, IdempotencyKey, Extensions,
    };
}

/// <summary>invocation-v1 kind 词域（语义分类保留；实现路径统一）。</summary>
public static class InvocationKinds
{
    public const string Analysis = "analysis";
    public const string Task = "task";
    public const string Workflow = "workflow";
    public const string Script = "script";
    public const string Subagent = "subagent";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Analysis, Task, Workflow, Script, Subagent,
    };

    public static bool IsKnown(string? kind)
        => !string.IsNullOrWhiteSpace(kind) && All.Contains(kind!.Trim(), StringComparer.OrdinalIgnoreCase);
}

/// <summary>报告来源词域（Report SPI 的通用判据字段）：框架自动归档 vs 手工登记，两类产物可区分。</summary>
public static class ReportSources
{
    public const string Framework = "framework";
    public const string Manual = "manual";

    public static bool IsKnown(string? source)
        => string.Equals(source, Framework, StringComparison.Ordinal)
           || string.Equals(source, Manual, StringComparison.Ordinal);
}
