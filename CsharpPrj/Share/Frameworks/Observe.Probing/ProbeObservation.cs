namespace Share.Observe.Probing;

/// <summary>观测的数值类别（决定下游如何聚合，不决定采集方式）。</summary>
public enum ProbeObservationKind
{
    /// <summary>单次样本（可求分位）。</summary>
    Sample = 0,

    /// <summary>单调累加计数。</summary>
    Counter = 1,

    /// <summary>瞬时水位（可保留 last/min/max）。</summary>
    Gauge = 2,
}

/// <summary>一条结构化观测：名字 + 类别 + 数值 + 单位 + 来源。</summary>
/// <param name="Name">稳定名字（跨运行可比；不允许拼时间戳）。</param>
/// <param name="Kind">数值类别。</param>
/// <param name="Value">数值。</param>
/// <param name="Unit">单位（ms / px / points / count / bool …）。</param>
/// <param name="Source">来源标记（如 <c>skin.pixel</c> / <c>metric:frame.input</c>）。</param>
public readonly record struct ProbeObservation(
    string Name,
    ProbeObservationKind Kind,
    double Value,
    string Unit,
    string Source = "")
{
    public override string ToString()
        => Name + "=" + Value.ToString("0.###") + (Unit.Length == 0 ? string.Empty : Unit) + "(" + Kind + ")";
}

/// <summary>
/// 探针目标：被测对象的外部身份（只存标识，不持引用，避免把生命周期耦合进框架）。
/// </summary>
public readonly record struct ProbeTarget(string Kind, string Id)
{
    public string Describe() => Kind + ":" + Id;
}
