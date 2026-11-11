namespace Share.Observe.Probing;

/// <summary>
/// 探针失败的**结构化**原因（禁止用一句话字符串兜底）。
/// <para>领域原始码（如 <c>SkinProbeFailure</c>）放 <see cref="ProbeRunResult.SourceCode"/>，
/// 明细放 <see cref="ProbeRunResult.Detail"/>；三者分开，便于跨场景聚合。</para>
/// </summary>
public enum ProbeFailureReason
{
    /// <summary>无失败。</summary>
    None = 0,

    /// <summary>探针被显式关闭（证据里 attempts = 0，绝不等于通过）。</summary>
    Disabled = 1,

    /// <summary>目标不存在（未创建 / 找不到）。</summary>
    TargetMissing = 2,

    /// <summary>目标存在但不可用（未接线、零尺寸、未就绪）。</summary>
    TargetNotReady = 3,

    /// <summary>跑完了但一条观测都没有（由运行器自动判定，调用方无法遗漏）。</summary>
    NoObservations = 4,

    /// <summary>目标可用但违反约定（应绘制却未绘制等结构缺陷）。</summary>
    ContractViolation = 5,

    /// <summary>采集过程抛异常（明细带异常类型）。</summary>
    Exception = 6,

    /// <summary>声明了期望样本集，但实际只覆盖了一部分（结论为 <see cref="ProbeVerdict.Partial"/>）。</summary>
    CoverageShortfall = 7,
}

/// <summary>探针结论。判据只看结论，不看调用方是否声明「我在探针」。</summary>
public enum ProbeVerdict
{
    /// <summary>未运行（尚未 Complete）。</summary>
    NotRun = 0,

    /// <summary>观测成立：期望样本集全部覆盖且无失败。**不代表视觉阈值通过**（阈值判断不在探针内做）。</summary>
    Passed = 1,

    /// <summary>显式无数据（目标缺失/未就绪/零观测）。</summary>
    NoData = 2,

    /// <summary>失败（结构违约/异常）。</summary>
    Failed = 3,

    /// <summary>探针被关闭。</summary>
    Disabled = 4,

    /// <summary>部分成立：有观测但未覆盖声明的期望样本集（**永不落 Passed**）。</summary>
    Partial = 5,
}
