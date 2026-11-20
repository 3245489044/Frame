namespace Share.Frameworks.Operations;

/// <summary>
/// 一次提交（调用前凭证的唯一载体；字段即审计面）。
/// <para><see cref="Purpose"/> 必须是 macro 目标或 ⊥ 消除；<see cref="ExpectedOutcome"/> 必须可观测。
/// 缺项时 Host 记 <c>envelope-missing</c>（不静默放行）。</para>
/// </summary>
public sealed record OperationDescriptor(
    OperationKind Kind,
    string ScopeKey,
    string Purpose,
    string ExpectedOutcome,
    OperationCapability? Capability = null,
    object? Payload = null)
{
    /// <summary>凭证是否齐备（结构事实：两个非空字符串）。</summary>
    public bool HasEnvelope => !string.IsNullOrWhiteSpace(Purpose) && !string.IsNullOrWhiteSpace(ExpectedOutcome);
}
