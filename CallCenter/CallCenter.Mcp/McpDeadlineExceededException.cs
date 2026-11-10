using System;
using System.Threading;

namespace CallCenter.Mcp;

/// <summary>
/// 协议层截止到点（宿主注入的绝对截止）——<see cref="OperationCanceledException"/> 的**可分类子类**。
/// <para>
/// 纪律：① 仍属取消语义（INV-4：调用方不得把它降级为诊断文本 / 提供方错误）；
/// ② 类型即判据 —— 调用方按类型映射「截止超时」，禁靠消息字符串识别。裸
/// <see cref="OperationCanceledException"/> 无法区分「调用方取消」与「截止到点」，会把截止记成 provider 错误。
/// </para>
/// </summary>
public sealed class McpDeadlineExceededException : OperationCanceledException
{
    /// <param name="toolName">触发截止的工具名。</param>
    /// <param name="token">触发截止的合流令牌。</param>
    public McpDeadlineExceededException(string toolName, CancellationToken token)
        : base($"deadline-exceeded:{toolName}", token)
        => ToolName = toolName;

    /// <summary>触发截止的工具名（取证面）。</summary>
    public string ToolName { get; }
}
