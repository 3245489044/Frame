#nullable enable

using ContractFramework.Observability;

namespace Strategy.SurfaceHosting.Metrics;

/// <summary>
/// 「无值」的唯一表达：占位词单源 <see cref="UnknownTokens.Dash"/>。
/// <para>禁止用 <c>-1</c> / <c>0</c> / 裸 <c>null</c> 冒充「没测到」——那会与合法测量值同形
/// （<c>AX.NoSilentOutlet</c> / <c>Type.UnknownTokens</c>）。</para>
/// </summary>
public static class MetricAbsent
{
    /// <summary>缺值占位词（与全仓同一令牌）。</summary>
    public static readonly string Dash = UnknownTokens.Dash;

    /// <summary>三态投影：<paramref name="present"/> 且值非空 ⇒ 值本身；否则占位词。</summary>
    /// <param name="present">该测量本拍是否发生（结构判据，不由值反推）。</param>
    /// <param name="value">测量值。</param>
    public static object Of(bool present, object? value)
        => present && value is not null ? value : Dash;

    /// <summary>可空数值的三态投影（null = 未发生，0 是合法测量）。</summary>
    /// <param name="value">测量值。</param>
    public static object Of(long? value) => value is { } known ? known : Dash;

    /// <summary>可空数值的三态投影（int 重载，避免装箱分叉）。</summary>
    /// <param name="value">测量值。</param>
    public static object Of(int? value) => value is { } known ? known : Dash;
}
