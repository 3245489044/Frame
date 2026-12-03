#nullable enable

namespace Common.PlaceholderFramework.Core;

/// <summary>
/// 事实键的**唯一拼接实现**：<c>keyPrefix|msgId|subject</c>。
/// <para>为什么必须单源：发射判定（<see cref="LogFactPolicy.ShouldEmit"/>）、折叠键
/// （<see cref="LogFactPolicy.CollapseKeyOf"/>）、事实键（<see cref="LogFactPolicy.FactKeyOf"/>）、
/// 变化指纹（<see cref="LogFactPolicy.IsChanged"/>）与聚合窗口（<see cref="LogAggregatePolicy.Accept"/>）
/// 若各拼一套，任何一处加/减字段都会让「同一条事实」在不同层被当成不同键（2026-12-03 实测三处拼接）。</para>
/// </summary>
public static class LogFactKey
{
    /// <summary>段分隔符（单一常量；禁调用点手写 '|'）。</summary>
    public const char Separator = '|';

    /// <summary>拼装事实键。</summary>
    public static string Of(string keyPrefix, string msgId, string subject)
        => keyPrefix + Separator + msgId + Separator + subject;
}
