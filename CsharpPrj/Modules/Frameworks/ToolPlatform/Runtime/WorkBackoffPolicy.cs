using System;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>持久化作业队列的重试退避唯一公式：attempt 从 1 开始，封顶 3600 秒。</summary>
public static class WorkBackoffPolicy
{
    public const int DefaultBaseSeconds = 30;
    public const int MaxSeconds = 3600;

    public static int DelaySeconds(int attempt, int baseSeconds = DefaultBaseSeconds)
    {
        var safeBase = Math.Max(1, baseSeconds);
        var exponent = Math.Clamp(attempt - 1, 0, 10);
        var delay = safeBase * Math.Pow(2, exponent);
        return (int)Math.Min(MaxSeconds, Math.Max(1, delay));
    }
}
