#nullable enable

using System;

namespace Modules.Frameworks.FrameLink.Reasons;

/// <summary>
/// 失败原因串的**线格式语法与唯一解析点**：<c>分类码[|明细]…</c>。
/// <para><b>为什么必须有它</b>：桥把「状态分类」与「更具体的节奏/故障明细」拼成复合串
/// （<c>frame-not-ready|frame-warming</c>）。若对**整串**做等值比较，warming 会被吞掉、
/// 整条记成拒绝，帧内短路永不触发、同批卡逐张打引擎。</para>
/// <para><b>判据口径（按段解析，不是给某个词加特例）</b>：只要**任一段**是瞬态词，本帧就是瞬态。
/// 顺序无关——分类码恒在第一段、明细在后，判据不依赖拼接顺序。</para>
/// <para>「瞬态词集合」不在本工程：由宿主经 <c>segmentIsTransient</c> 注入（词表仍是契约层单源），
/// 本类只把该判据**逐段**应用，不另立第二张表。</para>
/// </summary>
public static class FrameReasonLine
{
    /// <summary>分段符（生产方的拼接点与读侧的唯一约定）。</summary>
    public const char SegmentSeparator = '|';

    /// <summary>任一段满足 <paramref name="segmentIsTransient"/> ⇒ 本帧是节奏问题（下一拍再来），不是故障。</summary>
    /// <param name="reason">复合原因串（可空）。</param>
    /// <param name="segmentIsTransient">单段瞬态判据（由宿主词表提供）。</param>
    public static bool IsTransient(string? reason, Func<string, bool> segmentIsTransient)
    {
        ArgumentNullException.ThrowIfNull(segmentIsTransient);
        if (string.IsNullOrEmpty(reason)) return false;
        var start = 0;
        while (true)
        {
            var at = reason.IndexOf(SegmentSeparator, start);
            var end = at < 0 ? reason.Length : at;
            if (segmentIsTransient(reason.Substring(start, end - start))) return true;
            if (at < 0) return false;
            start = at + 1;
        }
    }

    /// <summary>任一段等于 <paramref name="code"/>（受控词比较；大小写敏感，词表本身小写）。</summary>
    public static bool Matches(string? reason, string code)
    {
        if (string.IsNullOrEmpty(reason) || string.IsNullOrEmpty(code)) return false;
        var start = 0;
        while (true)
        {
            var at = reason.IndexOf(SegmentSeparator, start);
            var end = at < 0 ? reason.Length : at;
            if (end - start == code.Length && reason.AsSpan(start, end - start).SequenceEqual(code))
            {
                return true;
            }

            if (at < 0) return false;
            start = at + 1;
        }
    }

    /// <summary>是否被外部取消（按段判定；取消同属瞬态，但不得触发回退）。</summary>
    public static bool IsCanceled(string? reason, string canceledCode) => Matches(reason, canceledCode);
}
