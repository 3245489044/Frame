namespace WorkflowExecution.Iteration.Stages;

/// <summary>工作流实例事实（<c>iteration.workflow</c> 的载荷）：实例标识 + 启动时刻。</summary>
public sealed record IterationWorkflowInstance(
    string InstanceId,
    DateTimeOffset StartedAtUtc);

/// <summary>
/// 上下文帧（<c>iteration.context.frame</c> 的载荷）：引用来源 + 缺失来源 + 指纹。
/// <para><see cref="Dropped"/> 显式登记计划内但缺失的源（禁静默丢弃）；<see cref="Fingerprint"/> 无稳定事实时为 null。</para>
/// </summary>
public sealed record IterationContextFrame(
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> Dropped,
    string? Fingerprint);

/// <summary>变更应用日志（<c>iteration.change.journal</c> 的载荷）：已应用 / 失败分区。</summary>
public sealed record IterationChangeJournal(
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Failed);

/// <summary>验证报告（<c>iteration.verify.report</c> 的载荷）：检查项声明序 + 逐项结果。</summary>
public sealed record IterationVerifyReport(
    IReadOnlyList<string> Checks,
    IReadOnlyDictionary<string, bool> Results);

/// <summary>结算记录（<c>iteration.finalization</c> 的载荷）：只记录事实是否存在，不阻断。</summary>
public sealed record IterationFinalizationRecord(
    bool HasChangeJournal,
    bool HasVerifyReport,
    bool HasGoalVerdict);
