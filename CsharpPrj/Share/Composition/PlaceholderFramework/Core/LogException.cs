#nullable enable

using System.Text;

namespace Common.PlaceholderFramework.Core;

/// <summary>
/// 异常在日志正文里的唯一展开出口。
/// <para>
/// 为什么必须统一：<c>TypeInitializationException</c> 只给外层消息时，真正导致静态构造失败的字段/依赖
/// 完全不可见（2026-11-22 日志实证：栈止于 <c>get_Shared()</c>）。本类递归展开
/// <see cref="Exception.InnerException"/>，至少 3 层，并保留首帧栈，避免每个 catch 各写一套。
/// </para>
/// </summary>
public static class LogException
{
    /// <summary>默认展开层数（含外层）。</summary>
    public const int DefaultDepth = 3;

    /// <summary>把异常展开为单行文本：<c>Type: Message | inner[1]: Type: Message ...</c>。</summary>
    public static string Describe(Exception? exception, int depth = DefaultDepth)
    {
        if (exception is null) return string.Empty;
        if (depth < 1) depth = 1;

        var builder = new StringBuilder();
        var current = exception;
        var index = 0;

        while (current is not null && index < depth)
        {
            if (index > 0) builder.Append(" | inner[").Append(index).Append("]: ");
            builder.Append(current.GetType().Name).Append(": ").Append(current.Message);

            var frame = FirstStackFrame(current);
            if (!string.IsNullOrEmpty(frame))
            {
                builder.Append(" @ ").Append(frame);
            }

            current = current.InnerException;
            index++;
        }

        if (current is not null)
        {
            builder.Append(" | inner[").Append(index).Append("+]: (truncated)");
        }

        return builder.ToString();
    }

    /// <summary>首帧栈（无 PDB/无栈时返回空串；只取一行，避免把多行栈塞进日志正文）。</summary>
    public static string FirstStackFrame(Exception exception)
    {
        var stack = exception.StackTrace;
        if (string.IsNullOrWhiteSpace(stack)) return string.Empty;

        foreach (var line in stack.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            return trimmed;
        }

        return string.Empty;
    }
}
