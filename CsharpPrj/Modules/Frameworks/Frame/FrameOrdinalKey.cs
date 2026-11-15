#nullable enable

using System;
using System.Globalization;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 二级身份判别式：有单调序号用序号，无序号用调用方给的内容哈希（哈希算法不进内核）。
/// <para>内核只提供「序号优先」的形状；前缀与哈希算法属域，由调用方传入完整串。</para>
/// </summary>
/// <param name="Value">判别式文本（序号或内容哈希；不透明，只用于相等比较）。</param>
public readonly record struct FrameOrdinalKey(string Value)
{
    /// <summary>由帧 id 生成（序号恒 &gt; 0，故不会消费内容哈希）。</summary>
    /// <param name="id">帧 id。</param>
    public static FrameOrdinalKey Of(in FrameId id)
    {
        // 默认构造的 FrameId(0) 不携带序号：显式失败，免得不完整 id 被当成有效身份。
        if (id.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(id), id.Value, "帧 id 序号必须大于 0。");
        }

        return OfOrdinalOrHash(id.Value, string.Empty);
    }

    /// <summary>序号 &gt; 0 ⇒ 序号文本；否则用内容哈希。</summary>
    /// <param name="ordinal">到达序（&gt; 0 有效，&lt;= 0 表示缺省）。</param>
    /// <param name="contentHash">内容哈希（无序号时必填；空 ⇒ 抛异常，禁把缺省判成同一实体）。</param>
    public static FrameOrdinalKey OfOrdinalOrHash(long ordinal, string contentHash)
    {
        if (ordinal > 0)
        {
            return new FrameOrdinalKey(ordinal.ToString(CultureInfo.InvariantCulture));
        }

        if (string.IsNullOrEmpty(contentHash))
        {
            throw new ArgumentException(
                "无序号时必须提供内容哈希：空键会把不同实体判成同一实体。",
                nameof(contentHash));
        }

        return new FrameOrdinalKey(contentHash);
    }
}
