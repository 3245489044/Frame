namespace Share.Frameworks.Operations;

/// <summary>停滞判据声明（由 profile 提供；禁在 Provider 内写死静默阈值）。</summary>
public sealed record StallPolicy(TimeSpan SilentLimit, int EscalateAfter)
{
    public static StallPolicy Disabled { get; } = new(TimeSpan.Zero, 0);

    public bool IsEnabled => SilentLimit > TimeSpan.Zero;
}

/// <summary>
/// 操作快照（L4 唯一允许读的观测面）：答案 = 「它现在在哪、还活着吗、做了多少」。
/// <para><see cref="Counts"/> 只增；<see cref="LastExternalEvent"/> 是跨进程证据（禁以日志替代）。</para>
/// </summary>
public sealed record OperationSnapshot(
    string OperationId,
    OperationKind Kind,
    string ScopeKey,
    string Stage,
    DateTimeOffset AcceptedAt,
    DateTimeOffset LastBeatAt,
    IReadOnlyDictionary<string, long> Counts,
    string? LastExternalEvent)
{
    public TimeSpan Silent => DateTimeOffset.UtcNow - LastBeatAt;

    public BudgetTrace? Budget { get; init; }
}
