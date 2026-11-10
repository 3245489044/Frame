using System;
using System.Collections.Generic;
using System.Threading;
using CallCenter.Core.Tools;

namespace CallCenter.Mcp;

/// <summary>
/// 中性调用上下文 → MCP 上下文/信封的**唯一转换点**（DUP-02）：身份/截止/进度一次投影，
/// 所有折叠提供方与回环提供方共用，禁各自拼 <c>_meta</c>。
/// </summary>
public static class McpCallContextFactory
{
    /// <summary>进度桥（同步 relay，禁 <see cref="Progress{T}"/> 的异步投递）。</summary>
    public static IProgress<McpProgress>? ProgressOf(ToolCallContext? context)
        => context?.Progress is null
            ? null
            : new ToolProgressRelay<McpProgress>(p =>
                context.Progress.Report(new ToolProgress(p.Stage, p.Percent, p.Detail)));

    /// <summary>宿主约束键值（空值不写；全空 ⇒ 空字典）。</summary>
    public static IReadOnlyDictionary<string, string?> MetaOf(ToolCallContext? context)
    {
        var meta = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (context is null)
            return meta;

        Put(meta, McpProtocol.MetaKeys.CallId, context.CallId);
        Put(meta, McpProtocol.MetaKeys.RunId, context.RunId);
        // Round 未知（0）不写：缺键 = 未知，禁以 0 冒充"第 0 轮"。
        if (context.Round > 0)
            Put(meta, McpProtocol.MetaKeys.Round, context.Round.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Put(meta, McpProtocol.MetaKeys.TaskKey, context.TaskKey);
        Put(meta, McpProtocol.MetaKeys.HistoryId, context.HistoryId);
        Put(meta, McpProtocol.MetaKeys.WorkflowId, context.WorkflowId);
        if (context.DeadlineUtc is { } deadline)
            Put(meta, McpProtocol.MetaKeys.DeadlineUtc,
                deadline.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        return meta;
    }

    /// <summary>中性上下文 → MCP 调用上下文（进度 + 截止 + <c>_meta</c> 一次成型）。</summary>
    public static McpCallContext From(ToolCallContext? context)
        => new(
            Progress: ProgressOf(context),
            DeadlineUtc: context?.DeadlineUtc,
            Meta: MetaOf(context));

    private static void Put(Dictionary<string, string?> meta, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            meta[key] = value;
    }
}