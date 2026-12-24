using System;
using System.Text.RegularExpressions;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>读路径降级出口：catch 后必须带 degraded/reason，禁止静默吞成“健康/空集”。</summary>
public sealed record DegradationReport(bool Degraded, string? Reason)
{
    public static DegradationReport Ok { get; } = new(false, null);

    public static DegradationReport From(string scope, Exception exception)
        => new(true, DegradationFormat.Reason(scope, exception));
}

public static class DegradationFormat
{
    public static string Reason(string scope, Exception exception, int maxChars = 180)
    {
        var message = regex.Replace(exception.Message ?? string.Empty, "\\s+").Trim();
        var text = (string.IsNullOrWhiteSpace(scope) ? "degraded" : scope.Trim()) + ":" +
                   exception.GetType().Name + ":" + message;
        return text.Length <= maxChars ? text : text[..maxChars] + "…";
    }

    private static readonly Regex regex = new("\\s+", RegexOptions.Compiled);
}
