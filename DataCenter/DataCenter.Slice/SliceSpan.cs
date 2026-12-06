using Share.DataSlice;

namespace DataCenter.Slice;

/// <summary>行形状（适配层不认表）：键列 / 内容列由消费方注入（声明驱动），适配层零表名。</summary>
public sealed record SliceRowShape(string KeyColumn, string ContentColumn);

/// <summary>
/// 单表采集策略（表声明 <c>capture=full|probe|off</c> 在适配层的投影）。
/// <para>词 → 枚举的唯一映射点 = 组合根（AgentStorageBundle）；适配层不认声明文本。</para>
/// </summary>
public enum SliceCaptureMode
{
    /// <summary>整行主账 + 内容捕获。</summary>
    Full = 0,

    /// <summary>只做行形状探针（不写行级主账；缺口可见，禁静默当成完整）。</summary>
    Probe = 1,

    /// <summary>显式排除（不捕获、不记覆盖缺口）。</summary>
    Off = 2,
}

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
