using Modules.Threading;

namespace Share.Frameworks.Operations;

/// <summary>受控 verdict 词（与既有执行结果分类器同词表；禁自造第六个）。</summary>
public static class OperationVerdicts
{
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string Error = "error";
    public const string Skip = "skip";
    public const string Inconclusive = "inconclusive";
}

/// <summary>
/// 操作终态：<b>受理 ≠ 完成</b>（两个类型，禁止同义复用）。
/// </summary>
public abstract record OperationOutcome(string OperationId);

/// <summary>已受理：Host 已接管并登记，<b>不含完成承诺</b>（Detach 路径唯一产物）。</summary>
public sealed record AcceptedReceipt(string OperationId) : OperationOutcome(OperationId)
{
    public DateTimeOffset AcceptedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// 已完成：有终态 verdict + 预算裁决 + 计数。
/// <para><see cref="Termination"/> 为空表示自然完成；非空时必须是终止理由（预算/空闲/取消/宿主关闭）。</para>
/// </summary>
public sealed record CompletedOutcome(
    string OperationId,
    string Verdict,
    TerminationReason? Termination,
    IReadOnlyDictionary<string, long> Counts,
    string? Detail = null) : OperationOutcome(OperationId)
{
    public bool IsPass => string.Equals(Verdict, OperationVerdicts.Pass, StringComparison.Ordinal);

    public static CompletedOutcome Of(
        string operationId,
        string verdict,
        TerminationReason? termination = null,
        IReadOnlyDictionary<string, long>? counts = null,
        string? detail = null)
        => new(operationId, verdict, termination, counts ?? EmptyCounts, detail);

    private static readonly IReadOnlyDictionary<string, long> EmptyCounts =
        new Dictionary<string, long>(StringComparer.Ordinal);
}
