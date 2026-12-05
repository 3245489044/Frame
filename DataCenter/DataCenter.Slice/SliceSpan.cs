using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>行形状（适配层不认表）：键列 / 内容列由消费方注入（声明驱动），适配层零表名。</summary>
public sealed record SliceRowShape(string KeyColumn, string ContentColumn);

/// <summary>
/// 区间取数端口（只做 SQL 取数，差值语义仍在 <see cref="SliceQuery"/>）。
/// <para>按中性运行坐标过滤；未使用的过滤参数为 null（不解释业务语义）。</para>
/// </summary>
public interface ISliceSpanSource
{
    IReadOnlyList<ChangeRecord> GetChangesBySpan(
        string? scopeId,
        string? segmentId,
        int? ordinal,
        long seqLoExclusive,
        long seqHiInclusive);
}
