using System;
using System.Globalization;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>持久化作业队列状态词单源：Outbox 与蒸馏作业共用；Applied 为 Outbox 的终态成功别名。</summary>
public static class WorkQueueStatus
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string DeadLetter = "dead_letter";
    public const string Applied = "applied";

    public static bool IsTerminal(string? status)
        => string.Equals(status, Succeeded, StringComparison.Ordinal)
           || string.Equals(status, Failed, StringComparison.Ordinal)
           || string.Equals(status, DeadLetter, StringComparison.Ordinal)
           || string.Equals(status, Applied, StringComparison.Ordinal);
}

/// <summary>队列重试判定与下次可执行时间单源。</summary>
public static class WorkQueuePolicy
{
    public static bool IsDeadLetter(int attempts, int maxAttempts)
        => attempts >= Math.Max(1, maxAttempts);

    public static string? NextAttemptAtUtc(
        DateTimeOffset now,
        int attempt,
        int maxAttempts,
        int baseBackoffSeconds = WorkBackoffPolicy.DefaultBaseSeconds)
    {
        if (IsDeadLetter(attempt, maxAttempts)) return null;
        return now.AddSeconds(WorkBackoffPolicy.DelaySeconds(attempt, baseBackoffSeconds))
            .ToString("o", CultureInfo.InvariantCulture);
    }
}
