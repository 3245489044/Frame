namespace Share.Frameworks.Operations;

/// <summary>账本事件种类（受控词；新种类必须同时改门禁判据与 profile，禁散落字面量）。</summary>
public static class OperationEventKinds
{
    public const string Accepted = "accepted";
    /// <summary>预算根（一次操作恰一条；四问闭合的第一个答案）。</summary>
    public const string Budget = "budget";
    public const string Stage = "stage";
    public const string Beat = "beat";
    public const string Progress = "progress";
    public const string Capability = "capability";
    public const string Stalled = "stalled";
    public const string Sealed = "sealed";
    public const string Abandoned = "abandoned";
    public const string EventGap = "event-gap";
    public const string Rejected = "rejected";
}

/// <summary>
/// 账本一行（JSONL）：<c>(operationId, seq)</c> 单调；缺口由读取侧记 <see cref="OperationEventKinds.EventGap"/>。
/// </summary>
public sealed record OperationEvent(
    string OperationId,
    long Seq,
    DateTimeOffset At,
    string Kind,
    string Event,
    string ScopeKey,
    string? Stage = null,
    string? Detail = null,
    IReadOnlyDictionary<string, long>? Counts = null)
{
    public const string SchemaName = "operation-ledger-v1";
}

/// <summary>操作账本写者（唯一写入口）。</summary>
public interface IOperationLedgerWriter
{
    void Write(OperationEvent evt);
}

/// <summary>空写者（测试/关闭态；不产生副作用）。</summary>
public sealed class NullOperationLedgerWriter : IOperationLedgerWriter
{
    public static NullOperationLedgerWriter Instance { get; } = new();

    public void Write(OperationEvent evt) { }
}
